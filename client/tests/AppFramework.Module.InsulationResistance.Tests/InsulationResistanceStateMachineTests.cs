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
using AppFramework.Module.InsulationResistance.UI;
using AppFramework.Module.Integration;
using AppFramework.Module.InsulationResistance.Extensions;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Protocol;
using AppFramework.Module.InsulationResistance.Testing;
using AppFramework.Module.InsulationResistance.UI;
using AppFramework.Module.InsulationResistance.UI.ViewModels;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Builder;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class InsulationResistanceStateMachineTests
{
    static InsulationResistanceStateMachineTests() => RxAppBuilder.CreateReactiveUIBuilder().WithWpf().BuildApp();

    [Fact]
    public async Task InsulationWithoutSafetyFixture_FailsClosed_WithoutEnergize()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument);
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-NO-FIXTURE";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.False(Assert.Single(completed).Result.IsOk);
        Assert.Equal(0, instrument.QueryCount);
        Assert.DoesNotContain(Keithley2602Commands.Energize(context.ResolveRunSettings()), instrument.SentCommands);
        Assert.Contains("安全夹具", context.ErrorMessage);
        Assert.Equal(InsulationResistanceAddressTable.ResultNg, plc.Words["DM313"]);
    }

    [Fact]
    public async Task UnsafeFixture_FailsClosed_BeforeConnectingInstrumentFixture()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new(safe: false);
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().SoakSeconds = 0;
        context.ResolveRunSettings().SampleOffsetSeconds = 0;
        context.AttachMachine(new RecordingStateMachine());
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-UNSAFE";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.Equal(1, fixture.SafeChecks);
        Assert.Equal(0, fixture.ConnectCount);
        Assert.Equal(0, instrument.QueryCount);
        Assert.DoesNotContain(Keithley2602Commands.Energize(context.ResolveRunSettings()), instrument.SentCommands);
    }

    [Fact]
    public async Task SafetyFixture_RunsFullLifecycle_AndDischargeFailureIsReported()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new(dischargeSucceeds: false);
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().SoakSeconds = 0;
        context.ResolveRunSettings().SampleOffsetSeconds = 0;
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-FIXTURE";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        InsulationResistanceSubStationCompletedEventArgs completedResult = Assert.Single(completed);
        Assert.False(completedResult.Result.IsOk);
        Assert.Equal(InsulationResistanceOutcome.Invalid, completedResult.Result.Outcome);
        Assert.Equal(1, fixture.ConnectCount);
        Assert.Equal(1, fixture.DisconnectCount);
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
        Assert.Contains("安全释放失败", context.ErrorMessage);
        Assert.Contains("模拟放电失败", context.ErrorMessage);
    }

    [Fact]
    public async Task SafetyFixture_DischargeFailureLocksFaultAndSuppressesPlcResultReady()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new(dischargeSucceeds: false);
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().SoakSeconds = 0;
        context.ResolveRunSettings().SampleOffsetSeconds = 0;
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-FIXTURE";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        InsulationResistanceRunResult result = Assert.Single(completed);
        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.True(context.IsSafetyFaulted);
        Assert.Equal(1, fixture.ConnectCount);
        Assert.Equal(1, fixture.DisconnectCount);
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
        Assert.Equal(InsulationResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);

        fixture.DischargeSucceeds = true;
        Assert.True(await context.ConfirmSafetyRecoveredAsync());
        Assert.False(context.IsSafetyFaulted);
        await context.ReconcilePlcAcknowledgementsAsync();
        Assert.Equal(InsulationResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
    }

    [Fact]
    public async Task KeithleySafeOffFailure_SuppressesPlcResultReadyAcrossReconciliation()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        instrument.FailCommandNumber = 4;
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().SoakSeconds = 0;
        context.ResolveRunSettings().SampleOffsetSeconds = 0;
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-SAFEOFF";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        InsulationResistanceRunResult result = Assert.Single(completed);
        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("最终 SafeOff 失败", result.Error);
        Assert.Equal(1, fixture.DisconnectCount);
        Assert.True(context.IsSafetyFaulted);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);
    }

    [Fact]
    public async Task InsulationStartworkRejected_BlocksResultReadyWithoutLatchingSafetyFault()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([new RecordingValidator(
                PreTestValidationResult.Reject("UploadData", "20", "工装未就绪"))]), fixture);
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-START-NG";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();
        await context.ReconcilePlcAcknowledgementsAsync();

        // 开工检查拒绝不是一次测试：只回写 PLC NG，不合成结果（不落库、不上传）。
        Assert.Empty(completed);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(0, fixture.SafeChecks);
        Assert.Equal(InsulationResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.False(context.IsSafetyFaulted);
        Assert.True(context.IsResultReadyBlocked("工位1"));
    }

    [Fact]
    public async Task ManualStart_QueuesEnabledSubStationsWithManualBarcode_AndFiresStart()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument,
            fixture: new RecordingSafetyFixture());
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        context.SetPendingBarcode("SN-MANUAL");

        await context.StartFromIdleAsync();

        Assert.Contains(InsulationResistanceEvents.Start, machine.Events);
        Assert.Equal("SN-MANUAL", context.GetBarcode("工位1"));
        Assert.Equal(["工位1"], context.TakePendingRuns());
    }

    [Fact]
    public async Task ManualStart_WithoutBarcode_IsRejected()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument,
            fixture: new RecordingSafetyFixture());
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.StartFromIdleAsync());

        Assert.Empty(context.TakePendingRuns());
        Assert.DoesNotContain(InsulationResistanceEvents.Start, machine.Events);
    }

    [Fact]
    public async Task Th2690StateMachine_FailsClosedWithoutCommandsAndLatchesSafetyFault()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.TH2690);
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().EngineKind = InsulationResistanceEngineKind.Th2690;
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-TH2690";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        InsulationResistanceRunResult result = Assert.Single(completed);
        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(0, fixture.SafeChecks);
        Assert.Equal(0, fixture.ConnectCount);
        // TH2690 现在会真实加压，测量未确认安全时必须锁存安全故障并阻断后续轮次。
        Assert.True(context.IsSafetyFaulted);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);
    }

    [Fact]
    public async Task InsulationEmptyBarcode_RemainsBlockedAcrossReconciliation()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument, fixture: new RecordingSafetyFixture());
        context.StationSettings.TimestampFallbackWhenBarcodeEmpty = false;
        context.AttachMachine(new RecordingStateMachine());
        plc.Words["DM301"] = 1;

        await context.PollIdleAsync();
        await context.ReconcilePlcAcknowledgementsAsync();
        await context.ReconcilePlcAcknowledgementsAsync();

        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.True(context.IsResultReadyBlocked("工位1"));
        Assert.Contains("已阻断 PLC 结果就绪", context.ErrorMessage);
    }

    [Fact]
    public async Task InsulationEarlyCancellation_BlocksEveryTakenStation()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument, fixture: new RecordingSafetyFixture());
        InsulationResistanceProfileSection profile = context.ResolveRunSettings();
        profile.ChannelCount = 2;
        profile.Channels.Add(InsulationResistanceDefinition.Channel(2, 1_000_000, 1_000_000_000_000, true));
        context.StationSettings.SubStations.Add(new InsulationResistanceSubStation
        {
            Name = "工位2", AddressStart = 332, FirstChannel = 2, ChannelCount = 1, Enabled = true
        });
        context.AttachMachine(new RecordingStateMachine());
        plc.Words["DM301"] = 1;
        plc.Words["DM333"] = 1;
        plc.Strings["DM320"] = "SN-CANCEL-1";
        plc.Strings["DM351"] = "SN-CANCEL-2";

        await context.PollIdleAsync();
        using CancellationTokenSource cancellation = new();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), cancellation.Token));
        await context.ReconcilePlcAcknowledgementsAsync();

        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.True(context.IsResultReadyBlocked("工位1"));
        Assert.True(context.IsResultReadyBlocked("工位2"));
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM342"]);
    }

    [Fact]
    public void Descriptors_DeclareStableIdentityAndInstrumentCapabilities()
    {
        AssertDescriptor(new InsulationResistanceModuleDescriptor(), "InsulationResistance", 4, "Keithley2602");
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
    public void ResolveInstrument_InsulationBoundWrongType_DoesNotFallBack()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument wrong = InsulationResistanceFakes.CreateInstrument("1nF", HardwareDeviceTypes.TH2690, "BOUND");
        FakeInstrument expected = InsulationResistanceFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602);
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, wrong, expected), wrong,
            fixture: new RecordingSafetyFixture());

        Assert.Null(context.ResolveInstrument());
        Assert.Contains("BOUND", context.DeviceResolutionError);
        Assert.Contains(HardwareDeviceTypes.Keithley2602, context.DeviceResolutionError);
    }

    [Fact]
    public void ResolveInstrument_InsulationSameNameReplacement_ResolvesImmediately()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument original = InsulationResistanceFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602, "BOUND");
        FakeRegistry registry = InsulationResistanceFakes.CreateRegistry(plc, original);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc, registry, original,
            fixture: new RecordingSafetyFixture(), clock: () => now);
        Assert.Same(original, context.ResolveInstrument());

        Assert.True(registry.Unregister(HardwareCategory.Instrument, original.Name));
        FakeInstrument replacement = InsulationResistanceFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602, original.Name);
        registry.Register(replacement);

        Assert.Same(replacement, context.ResolveInstrument());
        Assert.Null(context.DeviceResolutionError);
    }

    [Fact]
    public async Task DebugPanel_Th2690UsesSafeCommandsAndRejectsFreeFormBeforeSending()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument keithley = InsulationResistanceFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602);
        FakeInstrument th2690 = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.TH2690);
        await th2690.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, keithley, th2690), fixture: new RecordingSafetyFixture());
        context.ResolveRunSettings().EngineKind = InsulationResistanceEngineKind.Th2690;
        InsulationResistanceDebugPanelViewModel panel = new(context, new InstrumentCommandCoordinator());

        Assert.False(panel.CanEditFreeCommand);
        Assert.Contains(panel.PreparedCommands, command => command.Command == AppFramework.Hardware.Instrument.TH2690.Th2690Commands.SourceOff);
        panel.CommandText = "VOLT 100";
        MethodInfo run = typeof(InsulationResistanceDebugPanelViewModel).GetMethod("RunAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)run.Invoke(panel, [panel.CommandText, false])!;

        Assert.Empty(th2690.SentCommands);
        Assert.Contains("TH2690", panel.ResponseText);

        context.ResolveRunSettings().EngineKind = InsulationResistanceEngineKind.Keithley2602;
        panel.RefreshTexts();
        Assert.True(panel.CanEditFreeCommand);
        Assert.Contains(panel.PreparedCommands, command => command.Command == Keithley2602Commands.SafeOff);
        Assert.DoesNotContain(panel.PreparedCommands,
            command => command.Command == AppFramework.Hardware.Instrument.TH2690.Th2690Commands.SourceOff);
    }

    private static void AssertDescriptor(ITestModuleDescriptor descriptor, string moduleId, int order, string instrumentTypeId)
    {
        Assert.Equal(typeof(object), descriptor.GetType().BaseType);
        TestModuleAttribute attribute = Assert.Single(descriptor.GetType().GetCustomAttributes(typeof(TestModuleAttribute), false).Cast<TestModuleAttribute>());
        Assert.Equal(moduleId, descriptor.ModuleId);
        Assert.Equal(moduleId, attribute.ModuleId);
        Assert.Equal(order, attribute.Order);
        Assert.Contains(instrumentTypeId, descriptor.Capabilities.AllowedInstrumentTypeIds!);
        if (moduleId == InsulationResistanceDefinition.Instance.ModuleId)
            Assert.Equal(["Keithley2602", "TH2690"], descriptor.Capabilities.AllowedInstrumentTypeIds!.OrderBy(id => id, StringComparer.Ordinal));
        else
            Assert.Equal(instrumentTypeId, Assert.Single(descriptor.Capabilities.AllowedInstrumentTypeIds!));
        Assert.Equal(typeof(InsulationResistanceProfileSection), descriptor.ProfileSectionType);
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
