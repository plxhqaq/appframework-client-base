using System.Runtime.CompilerServices;
using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;
using AppFramework.Module.InternalResistance;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Testing;
using AppFramework.Module.InternalResistance.UI.ViewModels;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Builder;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceStationViewModelTests : IDisposable
{
    static InternalResistanceStationViewModelTests() => ReactiveUiTestInitializer.EnsureInitialized();

    private readonly string _configDirectory;
    private readonly ConfigManager _config;

    public InternalResistanceStationViewModelTests()
    {
        _configDirectory = Path.Combine(Path.GetTempPath(), "ir-station-vm-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_configDirectory);
        _config = new ConfigManager(new ConfigOptions
        {
            BaseDirectory = _configDirectory,
            EnableFileWatcher = false,
        });
    }

    public void Dispose()
    {
        _config.Dispose();
        try
        {
            if (Directory.Exists(_configDirectory))
            {
                Directory.Delete(_configDirectory, recursive: true);
            }
        }
        catch (IOException)
        {
            // Temporary configuration cleanup must not change the test outcome.
        }
        catch (UnauthorizedAccessException)
        {
            // Temporary configuration cleanup must not change the test outcome.
        }
    }

    [Fact]
    public async Task Dispose_DrainsAcceptedSaveExactlyOnce_AndRebuildCanSaveNextResult()
    {
        BlockingPersistence persistence = new();
        InternalResistanceContext context = CreateContext();
        InternalResistanceStationViewModel viewModel = CreateViewModel(context, persistence);
        InternalResistanceSubStationCompletedEventArgs first = Completion("SN-1");

        context.PublishSubStationCompleted(first);
        await persistence.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Task dispose = Task.Run(viewModel.Dispose);
        bool completedBeforeSave = await Task.Delay(50).ContinueWith(_ => dispose.IsCompleted);
        try
        {
            Assert.False(completedBeforeSave);
        }
        finally
        {
            persistence.Release.SetResult();
        }

        await dispose.WaitAsync(TimeSpan.FromSeconds(5));
        context.PublishSubStationCompleted(Completion("SN-AFTER-DISPOSE"));
        await Task.Delay(50);
        Assert.Equal(1, persistence.SaveCount);

        using InternalResistanceStationViewModel rebuilt = CreateViewModel(context, persistence);
        context.PublishSubStationCompleted(Completion("SN-2"));
        rebuilt.Dispose();
        Assert.Equal(2, persistence.SaveCount);
        Assert.Equal(["SN-1", "SN-2"], persistence.SerialNumbers);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    public void CardColumnsFillSingleStationAndKeepPairs(int subStationCount, int expectedColumns)
    {
        InternalResistanceContext context = CreateContext();
        context.StationSettings.SubStations.Clear();
        for (int i = 0; i < subStationCount; i++)
            context.StationSettings.SubStations.Add(new InternalResistanceSubStation { Name = $"子站{i + 1}", Enabled = true });
        using InternalResistanceStationViewModel viewModel = CreateViewModel(context, new ImmediatePersistence());

        Assert.Equal(expectedColumns, viewModel.CardColumns);
    }

    [Fact]
    public void StationViewModel_ExposesManualStartCommand()
    {
        InternalResistanceContext context = CreateContext();
        using InternalResistanceStationViewModel viewModel = CreateViewModel(context, new ImmediatePersistence());

        Assert.NotNull(viewModel.StartCommand);
    }

    [Fact]
    public void ManualBarcode_IsStoredAsPlcEmptyFallback()
    {
        InternalResistanceContext context = CreateContext();
        using InternalResistanceStationViewModel viewModel = CreateViewModel(context, new ImmediatePersistence());

        viewModel.ManualBarcode = "SN-FALLBACK";

        Assert.Equal("SN-FALLBACK", context.PendingBarcode);
    }

    [Fact]
    public async Task Dispose_WaitsForAcceptedUploadAndRepeatedDisposeDoesNotDuplicateIt()
    {
        string configDirectory = Path.Combine(Path.GetTempPath(), "ir-station-upload-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDirectory);
        using ConfigManager config = new(new ConfigOptions
        {
            BaseDirectory = configDirectory,
            EnableFileWatcher = false,
        });
        config.Set(new SoftwareSettings { EnableResultUpload = true });
        BlockingUploadChannel channel = new();
        ResultUploadDispatcher dispatcher = new([channel], config);
        InternalResistanceContext context = CreateContext();
        InternalResistanceStationViewModel viewModel = CreateViewModel(
            context,
            new ImmediatePersistence(),
            new ResultUploadPayloadAssembler(),
            dispatcher);

        try
        {
            context.PublishSubStationCompleted(Completion("SN-UPLOAD"));
            await channel.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Task firstDispose = Task.Run(viewModel.Dispose);
            Task secondDispose = Task.Run(viewModel.Dispose);
            await Task.Delay(50);
            Assert.False(firstDispose.IsCompleted);
            Assert.False(secondDispose.IsCompleted);

            channel.Release.SetResult();
            await Task.WhenAll(firstDispose, secondDispose).WaitAsync(TimeSpan.FromSeconds(5));
            viewModel.Dispose();

            Assert.Single(channel.Payloads);
            Assert.Equal("SN-UPLOAD", channel.Payloads[0].SerialNumber);
        }
        finally
        {
            channel.Release.TrySetResult();
            viewModel.Dispose();
            try
            {
                if (Directory.Exists(configDirectory))
                {
                    Directory.Delete(configDirectory, recursive: true);
                }
            }
            catch (IOException)
            {
                // Temporary configuration cleanup must not change the test outcome.
            }
        }
    }

    [Fact]
    public void SelectedProfile_ShowsChannelPlaceholders_AndClearingRemovesThem()
    {
        InternalResistanceContext context = CreateContext();
        context.ProfileName = string.Empty;
        context.Profile = null;
        context.StationSettings.SubStations.Clear();
        context.StationSettings.SubStations.Add(new InternalResistanceSubStation
        {
            Name = "工位1",
            Enabled = true
        });
        TestProfile profile = new()
        {
            ProfileName = "P-IR",
            ModuleId = context.ModuleId,
            ModuleSection = new InternalResistanceProfileSection
            {
                Channels =
                [
                    .. Enumerable.Range(1, 6).Select(id => new InternalResistanceChannelConfig
                    {
                        ChannelId = id,
                        Label = $"CH{id}",
                        DetectionPoint = id == 1 ? "P1" : string.Empty,
                        LowerLimit = 0,
                        UpperLimit = 1000,
                        Enabled = true
                    })
                ]
            }
        };
        using InternalResistanceStationViewModel viewModel = CreateViewModel(
            context, new ImmediatePersistence(), profileManager: new FakeProfileManager(profile));

        Assert.Equal("--", viewModel.Cards[0].OverallText);
        Assert.Empty(viewModel.Cards[0].Readings);

        viewModel.SelectedProfile = "P-IR";

        InternalResistanceSubStationCardViewModel card = viewModel.Cards[0];
        Assert.Equal(Enumerable.Range(1, 6), card.Readings.Select(r => r.ChannelId));
        Assert.Equal("1(P1)", card.Readings[0].Label);
        Assert.Equal("--", card.Readings[0].ValueText);
        Assert.Equal("--", card.Readings[0].ResultText);
        Assert.Equal(2, card.ReadingColumnCount);
        Assert.Equal("--", card.Barcode);
        Assert.Equal("--", card.OverallText);
        Assert.Null(card.IsOk);

        viewModel.SelectedProfile = string.Empty;

        Assert.Empty(card.Readings);
        Assert.Equal(1, card.ReadingColumnCount);
        Assert.Empty(card.ReadingColumns[0].Rows);
    }

    [Fact]
    public void SelectedProfile_DefaultProfileSection_ShowsAll16ChannelPlaceholders()
    {
        InternalResistanceContext context = CreateContext();
        context.ProfileName = string.Empty;
        context.Profile = null;
        context.StationSettings.SubStations.Clear();
        context.StationSettings.SubStations.Add(new InternalResistanceSubStation
        {
            Name = "工位1",
            Enabled = true
        });
        TestProfile profile = new()
        {
            ProfileName = "P-IR-Default",
            ModuleId = context.ModuleId,
            ModuleSection = new InternalResistanceProfileSection()
        };
        using InternalResistanceStationViewModel viewModel = CreateViewModel(
            context, new ImmediatePersistence(), profileManager: new FakeProfileManager(profile));

        viewModel.SelectedProfile = "P-IR-Default";

        InternalResistanceSubStationCardViewModel card = viewModel.Cards[0];
        Assert.Equal(Enumerable.Range(1, 16), card.Readings.Select(r => r.ChannelId));
        Assert.Equal(2, card.ReadingColumnCount);
        Assert.All(card.ReadingColumns, column => Assert.Equal(8, column.Rows.Count));
    }

    [Fact]
    public void StartCommand_DisabledWithoutProfile_WhenBarcodeEntered()
    {
        InternalResistanceContext context = CreateContext();
        using InternalResistanceStationViewModel viewModel = CreateViewModel(context, new ImmediatePersistence());

        Assert.Equal([string.Empty], viewModel.Profiles);
        Assert.Equal(string.Empty, viewModel.SelectedProfile);
        System.Windows.Input.ICommand command = viewModel.StartCommand;
        Assert.False(command.CanExecute(null));
        viewModel.ManualBarcode = "SN-NO-PROFILE";
        Assert.False(command.CanExecute(null));
    }

    private static InternalResistanceSubStationCompletedEventArgs Completion(string serialNumber)
    {
        InternalResistanceSubStationResult result = new(
            "左", serialNumber, DateTimeOffset.Now, DateTimeOffset.Now,
            [new InternalResistanceChannelReading(1, "CH1", 1.5, 0, 10, true)], 1);
        GraphExecutionResult graph = InternalResistanceResultComposer.Compose(result);
        return new(result, graph, result.SubStationName, serialNumber,
            result.StartedAt.LocalDateTime, result.FinishedAt.LocalDateTime);
    }

    private static InternalResistanceContext CreateContext()
    {
        InternalResistanceContext context = new(
            1, "电阻工位", "P1", null, "PLC1", null, new EmptyRegistry());
        context.AttachMachine(new IdleStateMachine());
        return context;
    }

    private InternalResistanceStationViewModel CreateViewModel(
        InternalResistanceContext context,
        ITestResultPersistenceService persistence,
        ResultUploadPayloadAssembler? uploadAssembler = null,
        ResultUploadDispatcher? uploadDispatcher = null,
        IProfileManager? profileManager = null) =>
        new(context, profileManager ?? new FakeProfileManager(), _config, persistence, new SilentNotification(),
            (SysSharedResources)RuntimeHelpers.GetUninitializedObject(typeof(SysSharedResources)),
            uploadAssembler, uploadDispatcher);

    private sealed class ImmediatePersistence : ITestResultPersistenceService
    {
        public Task<PersistenceSaveResult> SaveAsync(TestResultPersistenceContext context) =>
            Task.FromResult(PersistenceSaveResult.Ok(context.SerialNumber));
    }

    private sealed class BlockingUploadChannel : IResultUploadChannel
    {
        public string ChannelId => "TEST";
        public bool IsEnabled => true;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public List<TestResultUploadPayload> Payloads { get; } = [];

        public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
        {
            Payloads.Add(payload);
            Entered.TrySetResult();
            await Release.Task;
        }
    }

    private sealed class BlockingPersistence : ITestResultPersistenceService
    {
        private int _saveCount;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SaveCount => Volatile.Read(ref _saveCount);
        public List<string> SerialNumbers { get; } = [];

        public async Task<PersistenceSaveResult> SaveAsync(TestResultPersistenceContext context)
        {
            Interlocked.Increment(ref _saveCount);
            SerialNumbers.Add(context.SerialNumber ?? string.Empty);
            Entered.TrySetResult();
            await Release.Task;
            return PersistenceSaveResult.Ok(context.SerialNumber);
        }
    }

    private sealed class FakeProfileManager(params TestProfile[] profiles) : IProfileManager
    {
        public event EventHandler? ProfilesChanged { add { } remove { } }
        public string ProfilesDirectory => string.Empty;
        public IReadOnlyList<string> GetAllProfileNames() => [.. profiles.Select(p => p.ProfileName)];
        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId) =>
            [.. profiles.Where(p => string.Equals(p.ModuleId, moduleId, StringComparison.Ordinal)).Select(p => p.ProfileName)];
        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId) =>
            [.. profiles.Where(p => string.Equals(p.ModuleId, moduleId, StringComparison.Ordinal))];
        public TestProfile? GetProfile(string name) =>
            profiles.FirstOrDefault(p => string.Equals(p.ProfileName, name, StringComparison.Ordinal));
        public void SaveProfile(TestProfile profile) => throw new NotSupportedException();
        public TestProfile Create(string moduleId, string name) => throw new NotSupportedException();
        public bool DeleteProfile(string name) => throw new NotSupportedException();
        public bool Exists(string name) => GetProfile(name) is not null;
        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath) => throw new NotSupportedException();
        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath) => throw new NotSupportedException();
    }

    private sealed class SilentNotification : INotificationService
    {
        public void Info(string message) { }
        public void Success(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void WarningGlobal(string message) { }
        public void RaiseCard(string key, AppMessageLevel level, string title, string message, bool ack, bool sticky = false) { }
    }

    private sealed class EmptyRegistry : IHardwareRegistry
    {
        public IReadOnlyList<IHardwareDevice> Devices => [];
        public event EventHandler<IHardwareDevice>? DeviceAdded { add { } remove { } }
        public event EventHandler<IHardwareDevice>? DeviceRemoved { add { } remove { } }
        public void Register(IHardwareDevice device) => throw new NotSupportedException();
        public bool Unregister(HardwareCategory category, string name) => false;
        public IHardwareDevice? Get(HardwareCategory category, string name) => null;
    }

    private sealed class IdleStateMachine : IStateMachine
    {
        public string Name => "IR-TEST";
        public string CurrentState => InternalResistanceStates.Wait;
        public MachineStatus Status => MachineStatus.Stopped;
        public string? LastError => null;
        public IStateMachineContext Context => throw new NotSupportedException();
        public event EventHandler<string>? StateChanged { add { } remove { } }
        public event EventHandler<StateMachineFaultedEventArgs>? Faulted { add { } remove { } }
        public Task StartAsync(string initialState, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task StopAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task TriggerEventAsync(string eventName, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public IReadOnlyList<string> GetAvailableEvents() => [];
        public void Dispose() { }
    }
}

internal static class ReactiveUiTestInitializer
{
    private static readonly Lazy<bool> Initialized = new(() =>
    {
        RxAppBuilder.CreateReactiveUIBuilder().WithWpf().BuildApp();
        return true;
    }, LazyThreadSafetyMode.ExecutionAndPublication);

    internal static void EnsureInitialized() => _ = Initialized.Value;
}
