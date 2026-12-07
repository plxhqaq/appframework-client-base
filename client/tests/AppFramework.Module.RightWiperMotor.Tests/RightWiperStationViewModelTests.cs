using System.Reflection;
using System.Windows.Threading;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.Scan.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Services;
using AppFramework.Module.RightWiperMotor.States;
using AppFramework.Module.RightWiperMotor.UI;
using AppFramework.Module.RightWiperMotor.UI.ViewModels;
using AppFramework.Orchestration.Stations;
using AppFramework.Orchestration.Stations.Models;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using ReactiveUI.Builder;
using ReactiveUI.Primitives;

namespace AppFramework.Module.RightWiperMotor.Tests;

[Collection("RightWiper UI")]
public sealed class RightWiperStationViewModelTests : IDisposable
{
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(), "right-wiper-station-ui", Guid.NewGuid().ToString("N"));
    private readonly ConfigManager _config;

    public RightWiperStationViewModelTests()
    {
        ReactiveUiTestInitializer.EnsureInitialized();
        Directory.CreateDirectory(_directory);
        _config = new ConfigManager(new ConfigOptions
        {
            BaseDirectory = _directory,
            EnableFileWatcher = false,
        });
    }

    [Fact]
    public void ResultRows_AlwaysContainNineNumberedItems()
    {
        RightWiperContext context = CreateContext();
        using RightWiperStationViewModel viewModel = CreateViewModel(context);

        Assert.Equal(9, viewModel.ResultItems.Count);
        Assert.Equal(Enumerable.Range(1, 9), viewModel.ResultItems.Select(row => row.RowNumber));
        Assert.Equal("N/A", viewModel.OverallResultText);
        Assert.Null(viewModel.OverallIsOk);
    }

    [Fact]
    public void ResultRows_FollowProfileDisplayOrder()
    {
        RightWiperProfileSection section = new()
        {
            NumericItemOrder =
            [
                nameof(RightWiperProfileSection.TakebackCurrent),
                nameof(RightWiperProfileSection.StaticCurrent),
            ],
        };
        RightWiperContext context = CreateContext();
        context.Profile = new TestProfile
        {
            ProfileName = "P1",
            ModuleId = RightWiperContext.ModuleIdValue,
            ModuleSection = section,
        };
        using RightWiperStationViewModel viewModel = CreateViewModel(context);

        Assert.Equal(9, viewModel.ResultItems.Count);
        Assert.Equal("TakebackCurrent", section.GetNumericItemOrder()[0]);
        Assert.Equal(section.TakebackCurrent.TestName, viewModel.ResultItems[0].ItemName);
        Assert.Equal(section.StaticCurrent.TestName, viewModel.ResultItems[1].ItemName);
        Assert.Equal(section.LoadSpeed.TestName, viewModel.ResultItems[2].ItemName);
        Assert.Equal(Enumerable.Range(1, 9), viewModel.ResultItems.Select(row => row.RowNumber));
    }

    [Fact]
    public void ProgressLog_IsOldestFirstAndBounded()
    {
        RightWiperContext context = CreateContext();
        using RightWiperStationViewModel viewModel = CreateViewModel(context);

        for (int i = 0; i < 600; i++)
        {
            context.ReportProgress($"message-{i}");
        }
        context.ReportProgress(" ");

        Assert.Equal(500, viewModel.LogItems.Count);
        Assert.Equal("message-100", viewModel.LogItems[0].Message);
        Assert.Equal("message-599", viewModel.LogItems[^1].Message);
        viewModel.ClearLogCommand.Execute().Subscribe(new VoidObserver());
        Assert.Empty(viewModel.LogItems);
    }

    [Fact]
    public void NumericResultReported_UpdatesMatchingRowLive()
    {
        RightWiperContext context = CreateContext();
        using RightWiperStationViewModel viewModel = CreateViewModel(context);

        RightWiperResultRowViewModel row = viewModel.ResultItems[0];
        Assert.Equal("—", row.ValueText);
        Assert.Null(row.IsOk);

        context.ReportNumericResult(new RightWiperNumericTestResult(
            row.ItemName, "mA", "[0,1];", 5, 5, false));

        Assert.Equal("5 mA", row.ValueText);
        Assert.False(row.IsOk);
    }

    [Fact]
    public void Statistics_AreRefreshedAndResetForOnlyThisStation()
    {
        RightWiperContext context = CreateContext();
        RightWiperStatisticsService statistics = new(_config);
        statistics.RecordResult("工位1", passed: true);
        statistics.RecordResult("工位1", passed: false);
        statistics.RecordResult("工位2", passed: true);
        using RightWiperStationViewModel viewModel = CreateViewModel(context, statistics);

        Assert.Equal(2, viewModel.TotalCount);
        Assert.Equal(1, viewModel.PassCount);
        Assert.Equal(1, viewModel.FailCount);
        Assert.Equal("50.00%", viewModel.YieldText);

        viewModel.ResetStatisticsCommand.Execute().Subscribe(new VoidObserver());

        Assert.Equal(0, viewModel.TotalCount);
        Assert.Equal(1, statistics.Get("工位2").Total);
    }

    [Fact]
    public void ResetStatistics_DoesNothing_WhenConfirmationCancelled()
    {
        RightWiperContext context = CreateContext();
        RightWiperStatisticsService statistics = new(_config);
        statistics.RecordResult("工位1", passed: true);
        using RightWiperStationViewModel viewModel = CreateViewModel(context, statistics, () => false);

        viewModel.ResetStatisticsCommand.Execute().Subscribe(new VoidObserver());

        Assert.Equal(1, viewModel.TotalCount);
        Assert.Equal(1, statistics.Get("工位1").Total);
    }

    [Fact]
    public void SelectedProfile_UpdatesContextAndStationSettings()
    {
        _config.Set(new StationSettings
        {
            Stations = [new StationHardwareConfig { StationName = "工位1" }],
        });
        RightWiperContext context = CreateContext();
        using RightWiperStationViewModel viewModel = CreateViewModel(context);

        viewModel.SelectedProfile = "P1";

        Assert.Equal("P1", context.ProfileName);
        Assert.NotNull(context.ProfileSection);
        Assert.Equal("P1", _config.Get<StationSettings>().Stations.Single().ProfileName);
    }

    [Fact]
    public async Task EmptyManualBarcode_UsesTimestampFallback()
    {
        RightWiperContext context = CreateContext();
        using RightWiperStationViewModel viewModel = CreateViewModel(context);
        TaskCompletionSource serialReceived = new(TaskCreationOptions.RunContinuationsAsynchronously);
        context.SerialNumberChanged += (_, _) => serialReceived.TrySetResult();
        await context.StateMachine.StartAsync(RightWiperStates.Wait);
        try
        {
            viewModel.ConfirmBarcodeCommand.Execute().Subscribe(new VoidObserver());
            await serialReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Matches(@"^\d{17}$", context.SerialNumber);
            Assert.Equal(string.Empty, viewModel.ManualBarcode);
        }
        finally
        {
            await context.StateMachine.StopAsync();
        }
    }

    [Fact]
    public void AndroidStatus_AndReconnectCommand_FollowBoundDevice()
    {
        IAndroidBoardDevice android = DispatchProxy.Create<IAndroidBoardDevice, HardwareProxy>();
        HardwareProxy proxy = (HardwareProxy)android;
        RightWiperContext context = CreateContext();
        context.AndroidDevice = android;
        using RightWiperStationViewModel viewModel = CreateViewModel(context);

        Assert.True(viewModel.HasAndroid);
        Assert.NotEqual("未绑定", viewModel.AndroidStateText);
        proxy.State = HardwareConnectionState.Connected;
        proxy.RaiseStateChanged();
        Assert.Equal(LanguageManager.Instance["DH_State_Connected"], viewModel.AndroidStateText);
    }

    [Fact]
    public void Descriptor_ContributesSingletonStatisticsAndCustomStationType()
    {
        RightWiperModuleDescriptor descriptor = new();
        ServiceDescriptor service = descriptor.ContributeServices().Single(
            item => item.ServiceType == typeof(RightWiperStatisticsService));

        Assert.Equal(ServiceLifetime.Singleton, service.Lifetime);
        Assert.Equal(typeof(RightWiperStationViewModel), descriptor.StationViewModelType);
    }

    private RightWiperContext CreateContext(string profileName = "")
    {
        IPlcClient plc = DispatchProxy.Create<IPlcClient, HardwareProxy>();
        return new RightWiperContext(1, "工位1", profileName, plc, new FakeBoardClient())
        {
            Profile = string.IsNullOrEmpty(profileName) ? null : new TestProfile
            {
                ProfileName = profileName,
                ModuleId = RightWiperContext.ModuleIdValue,
                ModuleSection = new RightWiperProfileSection(),
            },
        };
    }

    private RightWiperStationViewModel CreateViewModel(
        RightWiperContext context,
        RightWiperStatisticsService? statistics = null,
        Func<bool>? confirmResetStatistics = null) =>
        new(
            context,
            new FakeProfileManager(),
            _config,
            new FakeScanManager(),
            new SilentNotification(),
            statistics ?? new RightWiperStatisticsService(_config),
            confirmResetStatistics ?? (() => true));

    public void Dispose()
    {
        _config.Dispose();
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class VoidObserver : IObserver<RxVoid>
    {
        public void OnNext(RxVoid value) { }
        public void OnError(Exception error) => throw error;
        public void OnCompleted() { }
    }

    public class HardwareProxy : DispatchProxy
    {
        private readonly List<EventHandler<HardwareStateChangedEventArgs>> _handlers = [];
        public object? Target { get; set; }
        public HardwareConnectionState State { get; set; } = HardwareConnectionState.Disconnected;

        public void RaiseStateChanged()
        {
            HardwareStateChangedEventArgs args = new(State, State);
            foreach (EventHandler<HardwareStateChangedEventArgs> handler in _handlers.ToArray())
            {
                handler((IHardwareDevice)Target!, args);
            }
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == "get_State")
            {
                return State;
            }
            if (targetMethod?.Name == "add_StateChanged" && args?[0] is EventHandler<HardwareStateChangedEventArgs> added)
            {
                _handlers.Add(added);
                return null;
            }
            if (targetMethod?.Name == "remove_StateChanged" && args?[0] is EventHandler<HardwareStateChangedEventArgs> removed)
            {
                _handlers.Remove(removed);
                return null;
            }
            return targetMethod?.ReturnType == typeof(Task)
                ? Task.CompletedTask
                : targetMethod?.ReturnType.IsValueType == true
                    ? Activator.CreateInstance(targetMethod.ReturnType)
                    : null;
        }
    }

    private sealed class FakeProfileManager : IProfileManager
    {
        private readonly TestProfile _profile = new()
        {
            ProfileName = "P1",
            ModuleId = RightWiperContext.ModuleIdValue,
            ModuleSection = new RightWiperProfileSection(),
        };
        public event EventHandler? ProfilesChanged { add { } remove { } }
        public string ProfilesDirectory => string.Empty;
        public IReadOnlyList<string> GetAllProfileNames() => ["P1"];
        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId) => ["P1"];
        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId) => [_profile];
        public TestProfile? GetProfile(string name) => name == "P1" ? _profile : null;
        public void SaveProfile(TestProfile profile) => throw new NotSupportedException();
        public TestProfile Create(string moduleId, string name) => throw new NotSupportedException();
        public bool DeleteProfile(string name) => throw new NotSupportedException();
        public bool Exists(string name) => name == "P1";
        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath) => throw new NotSupportedException();
        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath) => throw new NotSupportedException();
    }

    private sealed class FakeScanManager : IScanManager
    {
        public IReadOnlyList<IScanClient> Clients => [];
        public event EventHandler? TargetChanged { add { } remove { } }
        public event EventHandler<AutoScanTimeoutEventArgs>? AutoScanTimeout { add { } remove { } }
        public event EventHandler<ScanCodeReceivedEventArgs>? ScanCodeReceived { add { } remove { } }
        public string? ManualStation { get; private set; }
        public IScanClient? GetClient(string name) => null;
        public void StartAll() { }
        public void StopAll() { }
        public void UpdateRouting(ScanRoutingTable routing) { }
        public bool SelectStation(string stationName) => false;
        public void ClearStationTarget(string stationName) { }
        public bool IsStationSelected(string stationName) => false;
        public void NotifyManualSerialSubmitted(string stationName) => ManualStation = stationName;
        public Task ReconnectAsync(string name, CancellationToken cancellationToken = default) => Task.CompletedTask;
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
