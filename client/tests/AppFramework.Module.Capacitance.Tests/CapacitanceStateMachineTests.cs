using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Manager;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module;
using AppFramework.Module.Capacitance.UI;
using AppFramework.Module.Integration;
using AppFramework.Module.Capacitance.Extensions;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Protocol;
using AppFramework.Module.Capacitance.Testing;
using AppFramework.Module.Capacitance.UI.ViewModels;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Builder;

namespace AppFramework.Module.Capacitance.Tests;

public sealed class CapacitanceStateMachineTests
{
    static CapacitanceStateMachineTests() => RxAppBuilder.CreateReactiveUIBuilder().WithWpf().BuildApp();

    [Fact]
    public async Task StartworkRejected_WritesPlcNg_WithoutAnyInstrumentCommand()
    {
        // 同步开工 NG 必须先阻断仪表并完成 PLC 回写，但不合成结果（不落库、不上传）。
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+1.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        RecordingValidator validator = new(PreTestValidationResult.Reject("UploadData", "20", "工装未就绪"));
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            CapacitanceFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([validator]));
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        List<CapacitanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM901"] = 1;
        plc.Strings["DM320"] = "SN-START-NG";

        await context.PollIdleAsync();
        await new CapacitanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.Empty(completed);
        Assert.Equal(0, instrument.QueryCount);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(CapacitanceAddressTable.ResultNg, plc.Words["DM913"]);
        Assert.False(plc.Words.ContainsKey("DM914"));
        Assert.Equal((ushort)(CapacitanceAddressTable.AckResultReady | CapacitanceAddressTable.AckTesting), plc.Words["DM910"]);
        Assert.Equal("Capacitance", validator.Request?.ModuleId);
        Assert.Equal("SN-START-NG", validator.Request?.SerialNumber);
        Assert.Contains("工装未就绪", context.ErrorMessage);
        Assert.Contains(CapacitanceEvents.Reset, machine.Events);
    }

    [Fact]
    public async Task ManualStart_QueuesEnabledSubStationsWithManualBarcode_AndFiresStart()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+1.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            CapacitanceFakes.CreateRegistry(plc, instrument), instrument);
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        context.SetPendingBarcode("SN-MANUAL");

        await context.StartFromIdleAsync();

        Assert.Contains(CapacitanceEvents.Start, machine.Events);
        Assert.Equal("SN-MANUAL", context.GetBarcode("工位1"));
        Assert.Equal(["工位1"], context.TakePendingRuns());
    }

    [Fact]
    public async Task ManualStart_WithoutBarcode_IsRejected()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+1.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            CapacitanceFakes.CreateRegistry(plc, instrument), instrument);
        context.AttachMachine(new RecordingStateMachine());

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.StartFromIdleAsync());
    }

    [Fact]
    public async Task StartworkPermitted_RunsBoundLcrEngine()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+1.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        RecordingValidator validator = new(PreTestValidationResult.Permit("UploadData"));
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            CapacitanceFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([validator]));
        context.AttachMachine(new RecordingStateMachine());
        List<CapacitanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM901"] = 1;
        plc.Strings["DM320"] = "SN-START-OK";

        await context.PollIdleAsync();
        await new CapacitanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.True(Assert.Single(completed).Result.IsOk);
        Assert.Equal(1, instrument.QueriedCommands.Count(command => command == "FETC?"));
        Assert.Equal(CapacitanceAddressTable.ResultOk, plc.Words["DM913"]);
        Assert.Equal("Capacitance", validator.Request?.ModuleId);
        Assert.Equal(
        [
            "FREQ 1000",
            "VOLT 1",
            "FUNC:IMP CPD",
            "FUNC:IMP:RANG:AUTO ON",
            "APER MED",
            "TRIG:SOUR BUS",
            "TRIG"
        ], instrument.SentCommands);
    }

    [Fact]
    public async Task ThrowingResultSubscriber_StillWritesPlcAndReturnsToWait()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+2.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            CapacitanceFakes.CreateRegistry(plc, instrument), instrument);
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        bool threw = false;
        context.SubStationCompleted += (_, _) => { threw = true; throw new InvalidOperationException("订阅者异常"); };
        plc.Words["DM901"] = 1;
        plc.Strings["DM320"] = "SN-SUBSCRIBER";

        await context.PollIdleAsync();
        await new CapacitanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.True(threw);
        Assert.Equal(CapacitanceAddressTable.ResultOk, plc.Words["DM913"]);
        Assert.Equal((ushort)(CapacitanceAddressTable.AckResultReady | CapacitanceAddressTable.AckTesting), plc.Words["DM910"]);
        Assert.Contains(CapacitanceEvents.Reset, machine.Events);
        Assert.Contains("订阅者异常", context.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyBarcode_TimestampFallbackControlsWhetherRunStarts(bool fallbackEnabled)
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument instrument = CapacitanceFakes.CreateInstrument("+1.000000E-09,+0.000000E+00,+0");
        await instrument.ConnectAsync();
        DateTimeOffset now = new(2026, 11, 25, 8, 9, 10, 123, TimeSpan.Zero);
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            CapacitanceFakes.CreateRegistry(plc, instrument), instrument,
            clock: () => now);
        context.StationSettings.TimestampFallbackWhenBarcodeEmpty = fallbackEnabled;
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        List<CapacitanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM901"] = 1;

        await context.PollIdleAsync();

        if (fallbackEnabled)
        {
            Assert.Contains(CapacitanceEvents.Start, machine.Events);
            Assert.Empty(completed);
            await new CapacitanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
            CapacitanceSubStationCompletedEventArgs result = Assert.Single(completed);
            Assert.Equal("20261125080910123", result.SerialNumber);
            Assert.True(result.Result.IsOk);
        }
        else
        {
            Assert.Empty(completed);
            Assert.DoesNotContain(CapacitanceEvents.Start, machine.Events);
            Assert.Empty(instrument.SentCommands);
            Assert.Equal(0, instrument.QueryCount);
            Assert.Equal(CapacitanceAddressTable.ResultNg, plc.Words["DM913"]);
            Assert.Contains("条码为空", context.ErrorMessage);
        }
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(3, 2)]
    public void StationViewModel_CardColumnsFillSingleStationAndKeepPairs(int subStationCount, int expectedColumns)
    {
        using TempConfig temp = new();
        CapacitanceContext context = CreateViewModelContext();
        context.StationSettings.SubStations.Clear();
        for (int i = 0; i < subStationCount; i++)
            context.StationSettings.SubStations.Add(new CapacitanceSubStation { Name = $"子站{i + 1}", Enabled = true });
        using CapacitanceStationViewModel viewModel = CreateViewModel(context, new ImmediatePersistence(), temp.Config);

        Assert.Equal(expectedColumns, viewModel.CardColumns);
    }

    [Fact]
    public void StationViewModel_SelectedProfileShowsChannelPlaceholdersAndClearingRemovesThem()
    {
        using TempConfig temp = new();
        CapacitanceContext context = CreateViewModelContext();
        context.ProfileName = string.Empty;
        context.Profile = null;
        context.StationSettings.SubStations.Clear();
        context.StationSettings.SubStations.Add(new CapacitanceSubStation
        {
            Name = "工位1",
            Enabled = true
        });
        TestProfile profile = new()
        {
            ProfileName = "P-CAP",
            ModuleId = context.ModuleId,
            ModuleSection = new CapacitanceProfileSection
            {
                Channels =
                [
                    .. Enumerable.Range(1, 8).Select(id => new CapacitanceChannelConfig
                    {
                        ChannelId = id,
                        Label = id == 2 ? string.Empty : $"CH{id}",
                        LowerLimit = 1e-9,
                        UpperLimit = 1e-6,
                        Enabled = id != 8
                    })
                ]
            }
        };
        using CapacitanceStationViewModel viewModel = CreateViewModel(
            context, new ImmediatePersistence(), temp.Config, profileManager: new SingleProfileManager(profile));

        Assert.Equal("--", viewModel.Cards[0].OverallText);
        Assert.Empty(viewModel.Cards[0].Readings);

        viewModel.SelectedProfile = "P-CAP";

        CapacitanceSubStationCardViewModel card = viewModel.Cards[0];
        Assert.Equal(Enumerable.Range(1, 7), card.Readings.Select(r => r.ChannelId));
        Assert.Equal("CH2", card.Readings[1].Label);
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
    public void ProfileEditor_ModuleTitleUsesDefinitionResourceKey()
    {
        using CapacitanceProfileSectionEditorViewModel editor = new();

        Assert.Equal(LanguageManager.Instance["MOD_Capacitance"], editor.ModuleTitle);
        Assert.NotEqual("ModuleTitleKey", editor.ModuleTitle);
    }

    [Fact]
    public void ProfileEditor_NgRetryCount_WritesBackAndClamps()
    {
        using CapacitanceProfileSectionEditorViewModel editor = new();
        int changed = 0;
        editor.Load(new CapacitanceProfileSection(), () => changed++);

        editor.NgRetryCount = 4;

        Assert.Equal(4, ((CapacitanceProfileSection)editor.Section!).NgRetryCount);
        Assert.Equal(1, changed);
        editor.NgRetryCount = 99;
        Assert.Equal(10, editor.NgRetryCount);
        editor.NgRetryCount = -1;
        Assert.Equal(0, editor.NgRetryCount);
    }

    [Fact]
    public async Task StationViewModel_SavesBeforeUpload_AndDisposeWaitsForUpload()
    {
        string configDirectory = Path.Combine(Path.GetTempPath(), "rt-station-upload-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDirectory);
        using ConfigManager config = new(new ConfigOptions { BaseDirectory = configDirectory, EnableFileWatcher = false });
        config.Set(new SoftwareSettings { EnableResultUpload = true });
        List<string> events = [];
        BlockingPersistence persistence = new(events);
        BlockingUploadChannel channel = new(events);
        ResultUploadDispatcher dispatcher = new([channel], config);
        CapacitanceContext context = CreateViewModelContext();
        CapacitanceStationViewModel viewModel = CreateViewModel(context, persistence, config, dispatcher);
        Task? dispose = null;
        try
        {
            context.PublishSubStationCompleted(Completion("SN-SAVE-UPLOAD"));
            await persistence.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Empty(channel.Payloads);

            persistence.Release.SetResult();
            await channel.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(["save", "upload"], events);
            Assert.True(persistence.SaveCompleted);

            dispose = Task.Run(viewModel.Dispose);
            await Task.Delay(50);
            Assert.False(dispose.IsCompleted);
            channel.Release.SetResult();
            await dispose.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Single(channel.Payloads);
            Assert.Equal("SN-SAVE-UPLOAD", channel.Payloads[0].SerialNumber);
            Assert.Equal("Capacitance", channel.Payloads[0].ModuleId);
        }
        finally
        {
            persistence.Release.TrySetResult();
            channel.Release.TrySetResult();
            if (dispose is null) viewModel.Dispose();
            try { Directory.Delete(configDirectory, recursive: true); }
            catch (IOException) { }
        }
    }

    [Fact]
    public async Task StationViewModel_DatabaseFailureSkipsUpload()
    {
        string configDirectory = Path.Combine(Path.GetTempPath(), "rt-station-db-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(configDirectory);
        using ConfigManager config = new(new ConfigOptions { BaseDirectory = configDirectory, EnableFileWatcher = false });
        config.Set(new SoftwareSettings { EnableResultUpload = true });
        BlockingUploadChannel channel = new([]);
        CapacitanceContext context = CreateViewModelContext();
        CapacitanceStationViewModel viewModel = CreateViewModel(
            context, new ImmediatePersistence(databaseSaved: false), config, new ResultUploadDispatcher([channel], config));

        context.PublishSubStationCompleted(Completion("SN-DB-FAIL"));
        viewModel.Dispose();

        Assert.Empty(channel.Payloads);
        try { Directory.Delete(configDirectory, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void DiRegistration_ResolvesModuleEngineRunnerAndFactory()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        ServiceCollection services = new();
        services.AddSingleton<IProfileManager>(new EmptyProfileManager());
        services.AddSingleton<IStateMachineManager>(new StateMachineManager());
        services.AddSingleton<IHardwareRegistry>(CapacitanceFakes.CreateRegistry(plc));
        services.AddCapacitanceSystem(CapacitanceDefinition.Instance, _ => new Uc2836BEngine());
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<Uc2836BEngine>(provider.GetRequiredKeyedService<ICapacitanceEngine>("Capacitance"));
        Assert.NotNull(provider.GetRequiredKeyedService<CapacitanceSubStationRunner>("Capacitance"));
        Assert.NotNull(provider.GetRequiredKeyedService<CapacitanceStateMachineFactory>("Capacitance"));
        Assert.Same(InstrumentCommandCoordinator.Shared, provider.GetRequiredService<InstrumentCommandCoordinator>());
    }

    [Fact]
    public void Descriptor_DeclaresStableIdentityAndInstrumentCapabilities()
    {
        AssertDescriptor(new CapacitanceModuleDescriptor(), "Capacitance", 5, "UC2836B");
    }

    [Fact]
    public void SettingsPanel_OnlyChangesModuleSection_AndRejectsInvalidBarcodeLength()
    {
        CapacitanceStationSettingsPanelViewModel panel = new();
        StationHardwareConfig target = new()
        {
            StationName = "保留工位名",
            ModuleId = "Capacitance",
            ProfileName = "保留档案",
            ModuleSectionJson = "{}"
        };
        panel.Load(target, new FakeHardwareBinding(), () => { });
        string original = CapacitanceStationSectionSerializer.Serialize(panel.Section);
        Assert.Single(panel.Section.SubStations);
        Assert.True(panel.Section.SubStations[0].Enabled);

        panel.Section.BarcodeLength = 0;
        Assert.NotEmpty(panel.Validate());

        panel.BarcodeLength = 24;
        Assert.Empty(panel.Validate());

        StationHardwareConfig written = panel.WriteTo(target);
        Assert.Same(target, written);
        Assert.Equal("保留工位名", written.StationName);
        Assert.Equal("Capacitance", written.ModuleId);
        Assert.Equal("保留档案", written.ProfileName);
        Assert.NotEqual(original, written.ModuleSectionJson);
        Assert.NotEqual("{}", written.ModuleSectionJson);
        CapacitanceStationSection parsed = CapacitanceStationSectionSerializer.Parse(written.ModuleSectionJson);
        CapacitanceSubStation sub = Assert.Single(parsed.SubStations);
        Assert.Equal(24, parsed.BarcodeLength);
        Assert.True(sub.Enabled);
    }

    [Fact]
    public void SettingsPanel_NormalizesLegacyMultiSubStations_ToSingleEnabledSubStation()
    {
        CapacitanceStationSection legacy = new();
        legacy.SubStations =
        [
            new() { Name = "停用", Enabled = false },
            new() { Name = "保留", Enabled = true },
            new() { Name = "重复", Enabled = true }
        ];
        StationHardwareConfig target = new()
        {
            StationName = "工位A",
            ModuleId = "Capacitance",
            ModuleSectionJson = CapacitanceStationSectionSerializer.Serialize(legacy)
        };
        CapacitanceStationSettingsPanelViewModel panel = new();
        int changed = 0;

        panel.Load(target, new FakeHardwareBinding(), () => changed++);

        Assert.Equal(0, changed);
        CapacitanceSubStation sub = Assert.Single(panel.Section.SubStations);
        Assert.Equal("保留", sub.Name);
        Assert.True(sub.Enabled);
        CapacitanceStationSection written = CapacitanceStationSectionSerializer.Parse(panel.WriteTo(target).ModuleSectionJson);
        Assert.Equal("保留", Assert.Single(written.SubStations).Name);
        Assert.True(Assert.Single(written.SubStations).Enabled);
    }

    private sealed class FakeHardwareBinding : IStationHardwareBinding
    {
        public string ModuleId => "Capacitance";
        public string StationName => "保留工位名";
        public string CollectorName { get; set; } = string.Empty;
        public IReadOnlyList<IStationChannelSelection> ChannelSelections => [];
        public string PlcName { get; set; } = string.Empty;
        public int PlcStationNumber { get; set; }
        public string ScannerName { get; set; } = string.Empty;
        public string InstrumentName { get; set; } = string.Empty;
        public string AndroidDeviceName { get; set; } = string.Empty;
        public string ServoPressName { get; set; } = string.Empty;
        public IReadOnlyList<string> AvailableCollectors => [];
        public IReadOnlyList<string> AvailablePlcs => [];
        public IReadOnlyList<string> AvailableScanners => [];
        public IReadOnlyList<string> AvailableInstruments => [];
        public IReadOnlyList<string> AvailableAndroidDevices => [];
        public IReadOnlyList<string> AvailableServoPresses => [];
        public bool ShowsCollector => false;
        public bool ShowsChannels => false;
        public bool ShowsPlc => true;
        public bool ShowsScanner => false;
        public bool ShowsInstrument => true;
        public bool ShowsAndroidDevice => false;
        public bool ShowsServoPress => false;
        public bool ShowsChart => false;
        public string ChartTitle { get; set; } = string.Empty;
        public string ChartXAxisTitle { get; set; } = string.Empty;
        public string ChartYAxisTitle { get; set; } = string.Empty;
        public double DefaultXMin { get; set; }
        public double DefaultXMax { get; set; }
        public double DefaultYMin { get; set; }
        public double DefaultYMax { get; set; }
        public double ChartFontSize { get; set; } = 12;
    }

    [Fact]
    public void ResolveInstrument_BoundNameWithWrongType_FallsBackOnlyWithinRequiredType()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument wrong = CapacitanceFakes.CreateInstrument("1nF", "TH9110");
        FakeInstrument expected = CapacitanceFakes.CreateInstrument(
            "1nF", CapacitanceDefinition.Instance.InstrumentTypeId);
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            CapacitanceFakes.CreateRegistry(plc, wrong, expected), wrong);

        Assert.Same(expected, context.ResolveInstrument());
    }

    [Fact]
    public void ResolveInstrument_ReplacedSameNameBinding_IsPickedUpImmediately()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument original = CapacitanceFakes.CreateInstrument("", "UC2836B", "LCR-1");
        FakeRegistry registry = CapacitanceFakes.CreateRegistry(plc, original);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc, registry, original, clock: () => now);

        Assert.Same(original, context.ResolveInstrument());
        Assert.True(registry.Unregister(HardwareCategory.Instrument, original.Name));
        FakeInstrument replacement = CapacitanceFakes.CreateInstrument("", "UC2836B", original.Name);
        registry.Register(replacement);

        Assert.Same(replacement, context.ResolveInstrument());
    }

    [Fact]
    public void ResolveInstrument_NoMatchingConcreteType_ReturnsNull()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        FakeInstrument wrong = CapacitanceFakes.CreateInstrument("1nF", "TH9110");
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            CapacitanceFakes.CreateRegistry(plc, wrong), wrong);

        Assert.Null(context.ResolveInstrument());
    }

    private static void AssertDescriptor(ITestModuleDescriptor descriptor, string moduleId, int order, string instrumentTypeId)
    {
        Assert.Equal(typeof(object), descriptor.GetType().BaseType);
        TestModuleAttribute attribute = Assert.Single(descriptor.GetType().GetCustomAttributes(typeof(TestModuleAttribute), false).Cast<TestModuleAttribute>());
        Assert.Equal(moduleId, descriptor.ModuleId);
        Assert.Equal(moduleId, attribute.ModuleId);
        Assert.Equal(order, attribute.Order);
        Assert.Contains(instrumentTypeId, descriptor.Capabilities.AllowedInstrumentTypeIds!);
        Assert.Equal(instrumentTypeId, Assert.Single(descriptor.Capabilities.AllowedInstrumentTypeIds!));
        Assert.Equal(typeof(CapacitanceProfileSection), descriptor.ProfileSectionType);
    }

    private static CapacitanceContext CreateViewModelContext()
    {
        FakePlcClient plc = CapacitanceFakes.CreatePlc();
        CapacitanceContext context = CapacitanceFakes.CreateContext(
            CapacitanceDefinition.Instance, plc, CapacitanceFakes.CreateRegistry(plc));
        context.AttachMachine(new RecordingStateMachine());
        return context;
    }

    private static CapacitanceStationViewModel CreateViewModel(
        CapacitanceContext context,
        ITestResultPersistenceService persistence,
        IConfigManager configManager,
        ResultUploadDispatcher? dispatcher = null,
        IProfileManager? profileManager = null) =>
        new(context, profileManager ?? new EmptyProfileManager(), configManager, persistence, new SilentNotification(),
            (SysSharedResources)RuntimeHelpers.GetUninitializedObject(typeof(SysSharedResources)),
            new ResultUploadPayloadAssembler(), dispatcher);

    private sealed class TempConfig : IDisposable
    {
        public string Dir { get; }
        public ConfigManager Config { get; }

        public TempConfig()
        {
            Dir = Path.Combine(Path.GetTempPath(), "rt-station-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            Config = new ConfigManager(new ConfigOptions { BaseDirectory = Dir, EnableFileWatcher = false });
        }

        public void Dispose()
        {
            Config.Dispose();
            try { Directory.Delete(Dir, recursive: true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static CapacitanceSubStationCompletedEventArgs Completion(string serialNumber)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        CapacitanceRunResult result = new(
            "工位1", serialNumber, now, now,
            [new CapacitanceReading(1, "CH1", 1e-6, 1e-6, 1e-9, 1e-3, true, "C=1uF")],
            CapacitanceOutcome.Ok, 1);
        GraphExecutionResult graph = CapacitanceResultComposer.Compose(result, CapacitanceDefinition.Instance);
        return new(result, graph, result.SubStationName, serialNumber, now.DateTime, now.DateTime);
    }

    private sealed class ImmediatePersistence(bool databaseSaved = true) : ITestResultPersistenceService
    {
        public Task<PersistenceSaveResult> SaveAsync(TestResultPersistenceContext context) =>
            Task.FromResult(new PersistenceSaveResult
            {
                DatabaseSaved = databaseSaved,
                FileWriteOk = true,
                SerialNumber = context.SerialNumber
            });
    }

    private sealed class BlockingPersistence(List<string> events) : ITestResultPersistenceService
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool SaveCompleted { get; private set; }

        public async Task<PersistenceSaveResult> SaveAsync(TestResultPersistenceContext context)
        {
            Entered.TrySetResult();
            await Release.Task;
            SaveCompleted = true;
            events.Add("save");
            return PersistenceSaveResult.Ok(context.SerialNumber);
        }
    }

    private sealed class BlockingUploadChannel(List<string> events) : IResultUploadChannel
    {
        public string ChannelId => "TEST";
        public bool IsEnabled => true;
        public List<TestResultUploadPayload> Payloads { get; } = [];
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public async Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
        {
            events.Add("upload");
            Payloads.Add(payload);
            Entered.TrySetResult();
            await Release.Task;
        }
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

    private sealed class SingleProfileManager(params TestProfile[] profiles) : IProfileManager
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

    private sealed class EmptyProfileManager : IProfileManager
    {
        public event EventHandler? ProfilesChanged { add { } remove { } }
        public string ProfilesDirectory => string.Empty;
        public IReadOnlyList<string> GetAllProfileNames() => [];
        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId) => [];
        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId) => [];
        public TestProfile? GetProfile(string name) => null;
        public void SaveProfile(TestProfile profile) => throw new NotSupportedException();
        public TestProfile Create(string moduleId, string name) => throw new NotSupportedException();
        public bool DeleteProfile(string name) => throw new NotSupportedException();
        public bool Exists(string name) => false;
        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath) => throw new NotSupportedException();
        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath) => throw new NotSupportedException();
    }
}
