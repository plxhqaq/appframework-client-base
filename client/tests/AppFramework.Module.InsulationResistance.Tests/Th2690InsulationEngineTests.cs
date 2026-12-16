using System.Reflection;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Module;
using AppFramework.Module.Integration;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Protocol;
using AppFramework.Module.InsulationResistance.Testing;
using AppFramework.Module.InsulationResistance.UI;
using AppFramework.Module.InsulationResistance.UI.ViewModels;
using AppFramework.Module.InsulationResistance.UI.Views;

namespace AppFramework.Module.InsulationResistance.Tests;

public sealed class Th2690InsulationEngineTests
{
    [Fact]
    public async Task Run_FailsClosedWhenInstrumentIsNotTh2690DriverInstance()
    {
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument("*IDN?", "UNKNOWN", "FAKE");
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();

        InsulationResistanceRunResult result = await new Th2690InsulationEngine().RunAsync(
            instrument, profile, Station(), CancellationToken.None);

        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.Contains("不是 TH2690", result.Error);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
    }

    [Fact]
    public void Validate_AcceptsConfirmedRangesAndRejectsUnsafeCombinations()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        Assert.Empty(Validate(profile));

        profile.Th2690.SourceVoltageV = 100;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690SourceRange");
        profile.Th2690.SourceRange = 2;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690HighImpedanceRange");
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Interlock");
        profile.Th2690.SourceOffState = Th2690SourceOffState.Normal;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Interlock");
        profile.Th2690.InterlockConfirmed = true;
        Assert.Empty(Validate(profile));

        profile.Th2690.SourceVoltageV = 1001;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Voltage");
    }

    [Fact]
    public void Validate_RejectsUnsupportedEnumsAndInsufficientTimeout()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.Th2690.TestSpeed = (Th2690TestSpeed)99;
        profile.Th2690.CurrentLimitResistor = (Th2690CurrentLimitResistor)99;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Speed");
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690CurrentLimit");

        profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.Th2690.SamplingMode = Th2690SamplingMode.ByCount;
        profile.Th2690.SampleCount = 1;
        profile.Th2690.TriggerDelaySeconds = 1;
        profile.Th2690.SourceStartDelaySeconds = 2;
        profile.TriggerTimeoutMs = 3999;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690Timeout");
        profile.TriggerTimeoutMs = 4000;
        Assert.Empty(Validate(profile));
    }

    [Fact]
    public void Validate_RejectsInvalidRangeTextAndChannelLayout()
    {
        InsulationResistanceProfileSection profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.Channels[0].RangeText = "[10,1]";
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Limits");

        profile = InsulationResistanceFakesProfiles.ValidProfile();
        profile.ChannelCount = 2;
        Assert.Contains(Validate(profile), error => error.Key == "RT_Err_Th2690SingleChannel");
    }

    [Fact]
    public void Context_ResolvesTh2690AndReplacesSameNameBindingImmediately()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument original = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.TH2690, "BOUND");
        FakeRegistry registry = InsulationResistanceFakes.CreateRegistry(plc, original);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc, registry, original, clock: () => now);

        Assert.Same(original, context.ResolveInstrument());
        Assert.Null(context.DeviceResolutionError);

        Assert.True(registry.Unregister(HardwareCategory.Instrument, original.Name));
        FakeInstrument replacement = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.TH2690, original.Name);
        registry.Register(replacement);

        Assert.Same(replacement, context.ResolveInstrument());
        Assert.Null(context.DeviceResolutionError);
    }

    [Fact]
    public void ResolveInstrument_WrongBoundTypeDoesNotFallBack()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument wrong = InsulationResistanceFakes.CreateInstrument("", "OTHER", "BOUND");
        FakeInstrument expected = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.TH2690);
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, wrong, expected), wrong);

        Assert.Null(context.ResolveInstrument());
        Assert.Contains("BOUND", context.DeviceResolutionError);
        Assert.Contains(HardwareDeviceTypes.TH2690, context.DeviceResolutionError);
    }

    [Fact]
    public async Task DebugPanel_UsesPreparedSafeCommandsAndRejectsFreeFormBeforeSending()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument th2690 = InsulationResistanceFakes.CreateInstrument("", HardwareDeviceTypes.TH2690);
        await th2690.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, th2690), th2690);
        InsulationResistanceDebugPanelViewModel panel = new(context, new InstrumentCommandCoordinator());
        panel.RefreshRealtime();

        Assert.False(panel.CanEditFreeCommand);
        Assert.Contains(panel.PreparedCommands, command => command.Command == Th2690Commands.SourceOff);
        panel.CommandText = "VOLT 100";
        MethodInfo run = typeof(InsulationResistanceDebugPanelViewModel).GetMethod("RunAsync",
            BindingFlags.Instance | BindingFlags.NonPublic)!;
        await (Task)run.Invoke(panel, [panel.CommandText, false])!;

        Assert.Empty(th2690.SentCommands);
        Assert.Contains("TH2690", panel.ResponseText);

        panel.CommandText = Th2690Commands.SourceFunctionQuery;
        await (Task)run.Invoke(panel, [Th2690Commands.SourceFunctionQuery, true])!;
        Assert.Contains("OFF", panel.ResponseText);
    }

    [Fact]
    public void Descriptor_DeclaresTh2690OnlyCapabilityAndEditor()
    {
        InsulationResistanceModuleDescriptor descriptor = new();

        Assert.Equal("InsulationResistance", descriptor.ModuleId);
        TestModuleAttribute attribute = Assert.Single(typeof(InsulationResistanceModuleDescriptor)
            .GetCustomAttributes(typeof(TestModuleAttribute), false).Cast<TestModuleAttribute>());
        Assert.Equal(4, attribute.Order);
        Assert.Equal(typeof(InsulationResistanceProfileSectionEditorView), descriptor.ProfileSectionEditor!.ViewType);
        Assert.Equal(typeof(InsulationResistanceProfileSectionEditorViewModel), descriptor.ProfileSectionEditor.ViewModelType);
        Assert.Equal([HardwareDeviceTypes.TH2690], descriptor.Capabilities.AllowedInstrumentTypeIds!.ToArray());
    }

    [Fact]
    public async Task Context_FullStateMachineRun_WritesOkAndResultReady()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument);
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-OK";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        InsulationResistanceRunResult result = Assert.Single(completed);
        Assert.Equal(InsulationResistanceOutcome.Ok, result.Outcome);
        Assert.True(result.SafetyConfirmed);
        Assert.Equal(InsulationResistanceAddressTable.ResultOk, plc.Words["DM313"]);
        Assert.Equal(InsulationResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
    }

    [Fact]
    public async Task Context_MeasurementFailure_LatchesSafetyFaultAndSuppressesResultReadyUntilRecovered()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        instrument.AutoReturnException = new InvalidOperationException("模拟测量失败");
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument);
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-FAULT";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        InsulationResistanceRunResult result = Assert.Single(completed);
        Assert.Equal(InsulationResistanceOutcome.Invalid, result.Outcome);
        Assert.False(result.SafetyConfirmed);
        Assert.True(context.IsSafetyFaulted);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.Equal(InsulationResistanceAddressTable.ResultNg, plc.Words["DM313"]);

        Assert.True(await context.ConfirmSafetyRecoveredAsync());
        Assert.False(context.IsSafetyFaulted);
        await context.ReconcilePlcAcknowledgementsAsync();
        Assert.Equal(InsulationResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
    }

    [Fact]
    public async Task Context_PreTestReject_BlocksResultReadyWithoutInstrumentCommands()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([new RecordingValidator(
                PreTestValidationResult.Reject("UploadData", "20", "工装未就绪"))]));
        context.AttachMachine(new RecordingStateMachine());
        List<InsulationResistanceRunResult> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e.Result);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-REJECT";

        await context.PollIdleAsync();
        await new InsulationResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);
        await context.ReconcilePlcAcknowledgementsAsync();

        Assert.Empty(completed);
        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(InsulationResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal((ushort)1, plc.Words["DM314"]);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.False(context.IsSafetyFaulted);
        Assert.True(context.IsResultReadyBlocked("工位1"));
    }

    [Fact]
    public async Task Context_EmptyBarcodeRemainsBlocked()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        FakeInstrument instrument = InsulationResistanceFakes.CreateInstrument();
        await instrument.ConnectAsync();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc, instrument), instrument);
        context.StationSettings.TimestampFallbackWhenBarcodeEmpty = false;
        context.AttachMachine(new RecordingStateMachine());
        plc.Words["DM301"] = 1;

        await context.PollIdleAsync();
        await context.ReconcilePlcAcknowledgementsAsync();

        Assert.Empty(instrument.SentCommands);
        Assert.Empty(instrument.QueriedCommands);
        Assert.Equal(InsulationResistanceAddressTable.AckTesting, plc.Words["DM310"]);
        Assert.True(context.IsResultReadyBlocked("工位1"));
    }

    [Fact]
    public async Task Context_ManualStart_RequiresBarcodeAndQueuesStation()
    {
        FakePlcClient plc = InsulationResistanceFakes.CreatePlc();
        InsulationResistanceContext context = InsulationResistanceFakes.CreateContext(
            InsulationResistanceDefinition.Instance, plc,
            InsulationResistanceFakes.CreateRegistry(plc));
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.StartFromIdleAsync());
        Assert.Empty(context.TakePendingRuns());

        context.SetPendingBarcode("SN-MANUAL");
        await context.StartFromIdleAsync();
        Assert.Contains(InsulationResistanceEvents.Start, machine.Events);
        Assert.Equal("SN-MANUAL", context.GetBarcode("工位1"));
        Assert.Equal(["工位1"], context.TakePendingRuns());
    }

    private static IReadOnlyList<SectionValidationError> Validate(InsulationResistanceProfileSection profile) =>
        InsulationResistanceSectionValidator.ValidateProfile(profile, InsulationResistanceDefinition.Instance,
            new Th2690InsulationEngine());

    private static InsulationResistanceSubStation Station() => new()
    {
        Name = "工位1",
        AddressStart = 300,
        FirstChannel = 1,
        ChannelCount = 1,
        Enabled = true
    };
}
