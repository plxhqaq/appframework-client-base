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
using AppFramework.Module.EcgResistance.UI;
using AppFramework.Module.InsulationResistance.UI;
using AppFramework.Module.Integration;
using AppFramework.Module.ResistanceTest.Extensions;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.Protocol;
using AppFramework.Module.ResistanceTest.Testing;
using AppFramework.Module.ResistanceTest.UI;
using AppFramework.Module.ResistanceTest.UI.ViewModels;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI.Builder;

namespace AppFramework.Module.ResistanceTest.Tests;

public sealed class ResistanceTestStateMachineTests
{
    static ResistanceTestStateMachineTests() => RxAppBuilder.CreateReactiveUIBuilder().WithWpf().BuildApp();

    [Fact]
    public async Task StartworkRejected_WritesPlcNg_WithoutAnyInstrumentCommand()
    {
        // 同步开工 NG 必须先阻断仪表，再完成 PLC 回写和结果发布。
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1nF");
        await instrument.ConnectAsync();
        RecordingValidator validator = new(PreTestValidationResult.Reject("UploadData", "20", "工装未就绪"));
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([validator]));
        context.ResolveRunSettings().SetupCommands = ["FREQ?"];
        context.ResolveRunSettings().QueryCommand = "FETC?";
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        List<ResistanceTestSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-START-NG";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        ResistanceTestSubStationCompletedEventArgs result = Assert.Single(completed);
        Assert.False(result.Result.IsOk);
        Assert.Equal(ResistanceTestOutcome.Invalid, result.Result.Outcome);
        Assert.Equal(0, instrument.QueryCount);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(ResistanceTestAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal(ResistanceTestAddressTable.AckResultReady, plc.Words["DM310"]);
        Assert.Equal("Capacitance", validator.Request?.ModuleId);
        Assert.Equal("SN-START-NG", validator.Request?.SerialNumber);
        Assert.Contains("工装未就绪", context.ErrorMessage);
        Assert.Contains(ResistanceTestEvents.Reset, machine.Events);
    }

    [Theory]
    [InlineData("InsulationResistance")]
    [InlineData("Capacitance")]
    [InlineData("EcgResistance")]
    public async Task StartworkPermitted_RunsOnlyTheBoundModuleEngine(string moduleId)
    {
        ResistanceTestDefinition definition = Definition(moduleId);
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument(Payload(definition), definition.InstrumentTypeId);
        await instrument.ConnectAsync();
        RecordingValidator validator = new(PreTestValidationResult.Permit("UploadData"));
        RecordingSafetyFixture fixture = new();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            definition, plc, ResistanceTestFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([validator]), fixture);
        if (definition.EngineKind == ResistanceTestEngineKind.Keithley2602)
        {
            context.ResolveRunSettings().SoakSeconds = 0;
            context.ResolveRunSettings().SampleOffsetSeconds = 0;
        }
        else if (definition.EngineKind == ResistanceTestEngineKind.LcrSerial)
        {
            context.ResolveRunSettings().SetupCommands = ["FREQ?"];
            context.ResolveRunSettings().QueryCommand = "FETC?";
        }
        context.AttachMachine(new RecordingStateMachine());
        List<ResistanceTestSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-START-OK";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.True(Assert.Single(completed).Result.IsOk);
        Assert.Equal(1, instrument.QueryCount);
        Assert.Equal(ResistanceTestAddressTable.ResultOk, plc.Words["DM313"]);
        Assert.Equal(moduleId, validator.Request?.ModuleId);
        if (definition.EngineKind == ResistanceTestEngineKind.LcrSerial)
            Assert.Equal(["FREQ?", "CHAN1", "*TRG"], instrument.SentCommands);
    }

    [Fact]
    public async Task InsulationWithoutSafetyFixture_FailsClosed_WithoutEnergize()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument);
        context.AttachMachine(new RecordingStateMachine());
        List<ResistanceTestSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-NO-FIXTURE";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.False(Assert.Single(completed).Result.IsOk);
        Assert.Equal(0, instrument.QueryCount);
        Assert.DoesNotContain(Keithley2602Commands.Energize(context.ResolveRunSettings()), instrument.SentCommands);
        Assert.Contains("安全夹具", context.ErrorMessage);
        Assert.Equal(ResistanceTestAddressTable.ResultNg, plc.Words["DM313"]);
    }

    [Fact]
    public async Task UnsafeFixture_FailsClosed_BeforeConnectingInstrumentFixture()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new(safe: false);
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().SoakSeconds = 0;
        context.ResolveRunSettings().SampleOffsetSeconds = 0;
        context.AttachMachine(new RecordingStateMachine());
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-UNSAFE";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.Equal(1, fixture.SafeChecks);
        Assert.Equal(0, fixture.ConnectCount);
        Assert.Equal(0, instrument.QueryCount);
        Assert.DoesNotContain(Keithley2602Commands.Energize(context.ResolveRunSettings()), instrument.SentCommands);
    }

    [Fact]
    public async Task SafetyFixture_RunsFullLifecycle_AndDischargeFailureIsReported()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new(dischargeSucceeds: false);
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().SoakSeconds = 0;
        context.ResolveRunSettings().SampleOffsetSeconds = 0;
        context.AttachMachine(new RecordingStateMachine());
        List<ResistanceTestSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-FIXTURE";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        ResistanceTestSubStationCompletedEventArgs completedResult = Assert.Single(completed);
        Assert.False(completedResult.Result.IsOk);
        Assert.Equal(ResistanceTestOutcome.Invalid, completedResult.Result.Outcome);
        Assert.Equal(1, fixture.ConnectCount);
        Assert.Equal(1, fixture.DisconnectCount);
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
        Assert.Contains("安全释放失败", context.ErrorMessage);
        Assert.Contains("模拟放电失败", context.ErrorMessage);
    }

    [Fact]
    public async Task SafetyFixture_DischargeFailureLocksFaultAndSuppressesPlcResultReady()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new(dischargeSucceeds: false);
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().SoakSeconds = 0;
        context.ResolveRunSettings().SampleOffsetSeconds = 0;
        context.AttachMachine(new RecordingStateMachine());
        List<ResistanceTestRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-FIXTURE";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        ResistanceTestRunResult result = Assert.Single(completed);
        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.True(context.IsSafetyFaulted);
        Assert.Equal(1, fixture.ConnectCount);
        Assert.Equal(1, fixture.DisconnectCount);
        Assert.Equal(Keithley2602Commands.SafeOff, instrument.SentCommands[^1]);
        Assert.Equal(ResistanceTestAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal(ResistanceTestAddressTable.AckTesting, plc.Words["DM310"]);

        fixture.DischargeSucceeds = true;
        Assert.True(await context.ConfirmSafetyRecoveredAsync());
        Assert.False(context.IsSafetyFaulted);
        await context.ReconcilePlcAcknowledgementsAsync();
        Assert.Equal(ResistanceTestAddressTable.AckResultReady, plc.Words["DM310"]);
    }

    [Fact]
    public async Task KeithleySafeOffFailure_SuppressesPlcResultReadyAcrossReconciliation()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        instrument.FailCommandNumber = 4;
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().SoakSeconds = 0;
        context.ResolveRunSettings().SampleOffsetSeconds = 0;
        context.AttachMachine(new RecordingStateMachine());
        List<ResistanceTestRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-SAFEOFF";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        ResistanceTestRunResult result = Assert.Single(completed);
        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("最终 SafeOff 失败", result.Error);
        Assert.Equal(1, fixture.DisconnectCount);
        Assert.True(context.IsSafetyFaulted);
        Assert.Equal(ResistanceTestAddressTable.AckTesting, plc.Words["DM310"]);
    }

    [Fact]
    public async Task InsulationStartworkRejected_BlocksResultReadyWithoutLatchingSafetyFault()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([new RecordingValidator(
                PreTestValidationResult.Reject("UploadData", "20", "工装未就绪"))]), fixture);
        context.AttachMachine(new RecordingStateMachine());
        List<ResistanceTestRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-START-NG";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();
        await context.ReconcilePlcAcknowledgementsAsync();

        ResistanceTestRunResult result = Assert.Single(completed);
        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(0, fixture.SafeChecks);
        Assert.Equal(ResistanceTestAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal(ResistanceTestAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.False(context.IsSafetyFaulted);
        Assert.True(context.IsResultReadyBlocked("工位1"));
    }

    [Fact]
    public async Task Th2690StateMachine_FailsClosedWithoutCommandsAndLatchesSafetyFault()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("", HardwareDeviceTypes.TH2690);
        await instrument.ConnectAsync();
        RecordingSafetyFixture fixture = new();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument, fixture: fixture);
        context.ResolveRunSettings().EngineKind = ResistanceTestEngineKind.Th2690;
        context.AttachMachine(new RecordingStateMachine());
        List<ResistanceTestRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-TH2690";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        ResistanceTestRunResult result = Assert.Single(completed);
        Assert.Equal(ResistanceTestOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(0, fixture.SafeChecks);
        Assert.Equal(0, fixture.ConnectCount);
        // TH2690 现在会真实加压，测量未确认安全时必须锁存安全故障并阻断后续轮次。
        Assert.True(context.IsSafetyFaulted);
        Assert.Equal(ResistanceTestAddressTable.AckTesting, plc.Words["DM310"]);
    }

    [Fact]
    public async Task InsulationEmptyBarcode_RemainsBlockedAcrossReconciliation()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument, fixture: new RecordingSafetyFixture());
        context.StationSettings.TimestampFallbackWhenBarcodeEmpty = false;
        context.AttachMachine(new RecordingStateMachine());
        plc.Words["DM301"] = 1;

        await context.PollIdleAsync();
        await context.ReconcilePlcAcknowledgementsAsync();
        await context.ReconcilePlcAcknowledgementsAsync();

        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(ResistanceTestAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.True(context.IsResultReadyBlocked("工位1"));
        Assert.Contains("已阻断 PLC 结果就绪", context.ErrorMessage);
    }

    [Fact]
    public async Task InsulationEarlyCancellation_BlocksEveryTakenStation()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("1e-6,5", "Keithley2602");
        await instrument.ConnectAsync();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument, fixture: new RecordingSafetyFixture());
        ResistanceTestProfileSection profile = context.ResolveRunSettings();
        profile.ChannelCount = 2;
        profile.Channels.Add(ResistanceTestDefinition.Channel(2, 1_000_000, 1_000_000_000_000, true));
        context.StationSettings.SubStations.Add(new ResistanceTestSubStation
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
            new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), cancellation.Token));
        await context.ReconcilePlcAcknowledgementsAsync();

        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.True(context.IsResultReadyBlocked("工位1"));
        Assert.True(context.IsResultReadyBlocked("工位2"));
        Assert.Equal(ResistanceTestAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.Equal(ResistanceTestAddressTable.AckTesting, plc.Words["DM342"]);
    }

    [Fact]
    public async Task ThrowingResultSubscriber_StillWritesPlcAndReturnsToWait()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("2nF");
        await instrument.ConnectAsync();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument);
        context.ResolveRunSettings().SetupCommands = ["FREQ?"];
        context.ResolveRunSettings().QueryCommand = "FETC?";
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        bool threw = false;
        context.SubStationCompleted += (_, _) => { threw = true; throw new InvalidOperationException("订阅者异常"); };
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-SUBSCRIBER";

        await context.PollIdleAsync();
        await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.True(threw);
        Assert.Equal(ResistanceTestAddressTable.ResultOk, plc.Words["DM313"]);
        Assert.Equal(ResistanceTestAddressTable.AckResultReady, plc.Words["DM310"]);
        Assert.Contains(ResistanceTestEvents.Reset, machine.Events);
        Assert.Contains("订阅者异常", context.ErrorMessage);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EmptyBarcode_TimestampFallbackControlsWhetherRunStarts(bool fallbackEnabled)
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument instrument = ResistanceTestFakes.CreateInstrument("C=+1.000000e-9F");
        await instrument.ConnectAsync();
        DateTimeOffset now = new(2026, 11, 25, 8, 9, 10, 123, TimeSpan.Zero);
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, instrument), instrument,
            clock: () => now);
        context.ResolveRunSettings().SetupCommands = ["FREQ?"];
        context.ResolveRunSettings().QueryCommand = "FETC?";
        context.StationSettings.TimestampFallbackWhenBarcodeEmpty = fallbackEnabled;
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        List<ResistanceTestSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;

        await context.PollIdleAsync();

        if (fallbackEnabled)
        {
            Assert.Contains(ResistanceTestEvents.Start, machine.Events);
            Assert.Empty(completed);
            await new ResistanceTestTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
            ResistanceTestSubStationCompletedEventArgs result = Assert.Single(completed);
            Assert.Equal("20261125080910123", result.SerialNumber);
            Assert.True(result.Result.IsOk);
        }
        else
        {
            Assert.Empty(completed);
            Assert.DoesNotContain(ResistanceTestEvents.Start, machine.Events);
            Assert.Empty(instrument.SentCommands);
            Assert.Equal(0, instrument.QueryCount);
            Assert.Equal(ResistanceTestAddressTable.ResultNg, plc.Words["DM313"]);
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
        ResistanceTestContext context = CreateViewModelContext();
        context.StationSettings.SubStations.Clear();
        for (int i = 0; i < subStationCount; i++)
            context.StationSettings.SubStations.Add(new ResistanceTestSubStation { Name = $"子站{i + 1}", Enabled = true });
        using ResistanceTestStationViewModel viewModel = CreateViewModel(context, new ImmediatePersistence());

        Assert.Equal(expectedColumns, viewModel.CardColumns);
    }

    [Fact]
    public void ProfileEditor_ModuleTitleUsesDefinitionResourceKey()
    {
        using CapacitanceProfileSectionEditorViewModel editor = new();

        Assert.Equal(LanguageManager.Instance["MOD_Capacitance"], editor.ModuleTitle);
        Assert.NotEqual("ModuleTitleKey", editor.ModuleTitle);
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
        ResistanceTestContext context = CreateViewModelContext();
        ResistanceTestStationViewModel viewModel = CreateViewModel(context, persistence, dispatcher);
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
        ResistanceTestContext context = CreateViewModelContext();
        ResistanceTestStationViewModel viewModel = CreateViewModel(
            context, new ImmediatePersistence(databaseSaved: false), new ResultUploadDispatcher([channel], config));

        context.PublishSubStationCompleted(Completion("SN-DB-FAIL"));
        viewModel.Dispose();

        Assert.Empty(channel.Payloads);
        try { Directory.Delete(configDirectory, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public async Task KeyedServices_KeepThreeModuleRunnersAndFactoriesIsolated()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        ServiceCollection services = new();
        services.AddSingleton<IProfileManager>(new EmptyProfileManager());
        services.AddSingleton<IStateMachineManager>(new StateMachineManager());
        services.AddSingleton<IHardwareRegistry>(ResistanceTestFakes.CreateRegistry(plc));
        services.AddResistanceTestSystem(InsulationResistanceDefinition.Instance,
            _ => new Keithley2602InsulationEngine());
        services.AddResistanceTestSystem(CapacitanceDefinition.Instance,
            _ => new LcrSerialEngine());
        services.AddResistanceTestSystem(EcgResistanceDefinition.Instance,
            _ => new EcgResistanceEngine());
        using ServiceProvider provider = services.BuildServiceProvider();

        var engines = new[]
        {
            provider.GetRequiredKeyedService<IResistanceTestEngine>("InsulationResistance"),
            provider.GetRequiredKeyedService<IResistanceTestEngine>("Capacitance"),
            provider.GetRequiredKeyedService<IResistanceTestEngine>("EcgResistance")
        };
        Assert.IsType<Keithley2602InsulationEngine>(engines[0]);
        Assert.IsType<LcrSerialEngine>(engines[1]);
        Assert.IsType<EcgResistanceEngine>(engines[2]);
        Assert.Equal(3, engines.Distinct().Count());
        Assert.Equal(3, new[]
        {
            provider.GetRequiredKeyedService<ResistanceTestSubStationRunner>("InsulationResistance"),
            provider.GetRequiredKeyedService<ResistanceTestSubStationRunner>("Capacitance"),
            provider.GetRequiredKeyedService<ResistanceTestSubStationRunner>("EcgResistance")
        }.Distinct().Count());
        Assert.All(new[] { "InsulationResistance", "Capacitance", "EcgResistance" }, moduleId =>
            Assert.NotNull(provider.GetRequiredKeyedService<ResistanceTestStateMachineFactory>(moduleId)));
        Assert.Same(InstrumentCommandCoordinator.Shared, provider.GetRequiredService<InstrumentCommandCoordinator>());
    }

    [Fact]
    public void Descriptors_DeclareStableIdentityAndInstrumentCapabilities()
    {
        AssertDescriptor(new InsulationResistanceModuleDescriptor(), "InsulationResistance", 4, "Keithley2602");
        AssertDescriptor(new CapacitanceModuleDescriptor(), "Capacitance", 5, "LcrSerial");
        AssertDescriptor(new EcgResistanceModuleDescriptor(), "EcgResistance", 6, "TH2518A30");
    }

    [Fact]
    public void SettingsPanel_OnlyChangesModuleSection_AndRejectsOverlappingAddresses()
    {
        ResistanceTestStationSettingsPanelViewModel panel = new();
        StationHardwareConfig target = new()
        {
            StationName = "保留工位名",
            ModuleId = "Capacitance",
            ProfileName = "保留档案",
            ModuleSectionJson = "{}"
        };
        panel.Load(target, new FakeHardwareBinding(), () => { });
        string original = ResistanceTestStationSectionSerializer.Serialize(panel.Section);
        ResistanceTestSubStationRowViewModel second = panel.AddSubStation();
        Assert.Equal(332, second.AddressStart);
        second.AddressStart = 300;
        Assert.NotEmpty(panel.Validate());
        second.AddressStart = 332;
        Assert.Empty(panel.Validate());

        StationHardwareConfig written = panel.WriteTo(target);
        Assert.Same(target, written);
        Assert.Equal("保留工位名", written.StationName);
        Assert.Equal("Capacitance", written.ModuleId);
        Assert.Equal("保留档案", written.ProfileName);
        Assert.NotEqual(original, written.ModuleSectionJson);
        Assert.NotEqual("{}", written.ModuleSectionJson);
        Assert.True(panel.RemoveSubStation(panel.SubStations[1]));
        Assert.False(panel.RemoveSubStation(panel.SubStations[0]));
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
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument wrong = ResistanceTestFakes.CreateInstrument("1nF", "TH9110");
        FakeInstrument expected = ResistanceTestFakes.CreateInstrument(
            "1nF", CapacitanceDefinition.Instance.InstrumentTypeId);
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, wrong, expected), wrong);

        Assert.Same(expected, context.ResolveInstrument());
    }

    [Fact]
    public void ResolveInstrument_InsulationBoundWrongType_DoesNotFallBack()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument wrong = ResistanceTestFakes.CreateInstrument("1nF", HardwareDeviceTypes.TH2690, "BOUND");
        FakeInstrument expected = ResistanceTestFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602);
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, wrong, expected), wrong,
            fixture: new RecordingSafetyFixture());

        Assert.Null(context.ResolveInstrument());
        Assert.Contains("BOUND", context.DeviceResolutionError);
        Assert.Contains(HardwareDeviceTypes.Keithley2602, context.DeviceResolutionError);
    }

    [Fact]
    public void ResolveInstrument_InsulationSameNameReplacement_ResolvesImmediately()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument original = ResistanceTestFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602, "BOUND");
        FakeRegistry registry = ResistanceTestFakes.CreateRegistry(plc, original);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc, registry, original,
            fixture: new RecordingSafetyFixture(), clock: () => now);
        Assert.Same(original, context.ResolveInstrument());

        Assert.True(registry.Unregister(HardwareCategory.Instrument, original.Name));
        FakeInstrument replacement = ResistanceTestFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602, original.Name);
        registry.Register(replacement);

        Assert.Same(replacement, context.ResolveInstrument());
        Assert.Null(context.DeviceResolutionError);
    }

    [Fact]
    public void ResolveInstrument_NoMatchingConcreteType_ReturnsNull()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument wrong = ResistanceTestFakes.CreateInstrument("1nF", "TH9110");
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            CapacitanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, wrong), wrong);

        Assert.Null(context.ResolveInstrument());
    }

    [Fact]
    public async Task DebugPanel_Th2690UsesSafeCommandsAndRejectsFreeFormBeforeSending()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        FakeInstrument keithley = ResistanceTestFakes.CreateInstrument("1e-6,5", HardwareDeviceTypes.Keithley2602);
        FakeInstrument th2690 = ResistanceTestFakes.CreateInstrument("", HardwareDeviceTypes.TH2690);
        await th2690.ConnectAsync();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            ResistanceTestFakes.CreateRegistry(plc, keithley, th2690), fixture: new RecordingSafetyFixture());
        context.ResolveRunSettings().EngineKind = ResistanceTestEngineKind.Th2690;
        ResistanceTestDebugPanelViewModel panel = new(context, new InstrumentCommandCoordinator());

        Assert.False(panel.CanEditFreeCommand);
        Assert.Contains(panel.PreparedCommands, command => command.Command == AppFramework.Hardware.Instrument.TH2690.Th2690Commands.SourceOff);
        panel.CommandText = "VOLT 100";
        MethodInfo run = typeof(ResistanceTestDebugPanelViewModel).GetMethod("RunAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)run.Invoke(panel, [panel.CommandText, false])!;

        Assert.Empty(th2690.SentCommands);
        Assert.Contains("TH2690", panel.ResponseText);

        context.ResolveRunSettings().EngineKind = ResistanceTestEngineKind.Keithley2602;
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
        Assert.Equal(typeof(ResistanceTestProfileSection), descriptor.ProfileSectionType);
    }

    private static ResistanceTestDefinition Definition(string moduleId) => moduleId switch
    {
        "InsulationResistance" => InsulationResistanceDefinition.Instance,
        "Capacitance" => CapacitanceDefinition.Instance,
        "EcgResistance" => EcgResistanceDefinition.Instance,
        _ => throw new ArgumentOutOfRangeException(nameof(moduleId))
    };

    private static string Payload(ResistanceTestDefinition definition) => definition.EngineKind switch
    {
        ResistanceTestEngineKind.Keithley2602 => "1e-6,5",
        ResistanceTestEngineKind.LcrSerial => "C=+1.000000e-9F",
        ResistanceTestEngineKind.Th2518A30 => "CH1,100,+01",
        _ => throw new NotSupportedException()
    };

    private static ResistanceTestContext CreateViewModelContext()
    {
        FakePlcClient plc = ResistanceTestFakes.CreatePlc();
        ResistanceTestContext context = ResistanceTestFakes.CreateContext(
            CapacitanceDefinition.Instance, plc, ResistanceTestFakes.CreateRegistry(plc));
        context.AttachMachine(new RecordingStateMachine());
        return context;
    }

    private static ResistanceTestStationViewModel CreateViewModel(
        ResistanceTestContext context,
        ITestResultPersistenceService persistence,
        ResultUploadDispatcher? dispatcher = null) =>
        new(context, new EmptyProfileManager(), persistence, new SilentNotification(),
            (SysSharedResources)RuntimeHelpers.GetUninitializedObject(typeof(SysSharedResources)),
            new ResultUploadPayloadAssembler(), dispatcher);

    private static ResistanceTestSubStationCompletedEventArgs Completion(string serialNumber)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        ResistanceTestRunResult result = new(
            "工位1", serialNumber, now, now,
            [new ResistanceTestReading(1, "CH1", 1e-6, 1e-6, 1e-9, 1e-3, true, "C=1uF")],
            ResistanceTestOutcome.Ok, 1);
        GraphExecutionResult graph = ResistanceTestResultComposer.Compose(result, CapacitanceDefinition.Instance);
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
