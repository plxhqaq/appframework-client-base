using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Manager;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module;
using AppFramework.Module.EcgResistance.Extensions;
using AppFramework.Module.EcgResistance.Models;
using AppFramework.Module.EcgResistance.Protocol;
using AppFramework.Module.EcgResistance.Testing;
using AppFramework.Module.EcgResistance.UI;
using AppFramework.Module.EcgResistance.UI.ViewModels;
using AppFramework.Module.Integration;
using AppFramework.Service.Profile.Manager;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.EcgResistance.Tests;

public sealed class EcgResistanceStateMachineTests
{
    [Fact]
    public async Task StartworkRejected_WritesPlcNg_WithoutAnyInstrumentCommand()
    {
        FakePlcClient plc = EcgResistanceFakes.CreatePlc();
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("CH1,100,+01");
        await instrument.ConnectAsync();
        RecordingValidator validator = new(PreTestValidationResult.Reject("UploadData", "20", "工装未就绪"));
        EcgResistanceContext context = EcgResistanceFakes.CreateContext(
            EcgResistanceDefinition.Instance, plc,
            EcgResistanceFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([validator]));
        context.AttachMachine(new RecordingStateMachine());
        List<EcgResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-ECG-NG";

        await context.PollIdleAsync();
        await new EcgResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        // 开工检查拒绝不是一次测试：只回写 PLC NG，不合成结果（不落库、不上传）。
        Assert.Empty(completed);
        Assert.Equal(0, instrument.QueryCount);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(EcgResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal(EcgResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
        Assert.Equal("EcgResistance", validator.Request?.ModuleId);
        Assert.Equal("SN-ECG-NG", validator.Request?.SerialNumber);
        Assert.Contains("工装未就绪", context.ErrorMessage);
    }

    [Fact]
    public async Task ManualStart_QueuesEnabledSubStationsWithManualBarcode_AndFiresStart()
    {
        FakePlcClient plc = EcgResistanceFakes.CreatePlc();
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("CH1,100,+01");
        await instrument.ConnectAsync();
        EcgResistanceContext context = EcgResistanceFakes.CreateContext(
            EcgResistanceDefinition.Instance, plc,
            EcgResistanceFakes.CreateRegistry(plc, instrument), instrument);
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);
        context.SetPendingBarcode("SN-MANUAL");

        await context.StartFromIdleAsync();

        Assert.Contains(EcgResistanceEvents.Start, machine.Events);
        Assert.Equal("SN-MANUAL", context.GetBarcode("工位1"));
        Assert.Equal(["工位1"], context.TakePendingRuns());
    }

    [Fact]
    public async Task ManualStart_WithoutBarcode_IsRejected()
    {
        FakePlcClient plc = EcgResistanceFakes.CreatePlc();
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("CH1,100,+01");
        await instrument.ConnectAsync();
        EcgResistanceContext context = EcgResistanceFakes.CreateContext(
            EcgResistanceDefinition.Instance, plc,
            EcgResistanceFakes.CreateRegistry(plc, instrument), instrument);
        RecordingStateMachine machine = new();
        context.AttachMachine(machine);

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.StartFromIdleAsync());

        Assert.Empty(context.TakePendingRuns());
        Assert.DoesNotContain(EcgResistanceEvents.Start, machine.Events);
    }

    [Fact]
    public async Task StartworkPermitted_RunsTh2518Engine_AndWritesResultOk()
    {
        FakePlcClient plc = EcgResistanceFakes.CreatePlc();
        FakeInstrument instrument = EcgResistanceFakes.CreateInstrument("CH1,100,+01;CH2,200,+01");
        await instrument.ConnectAsync();
        RecordingValidator validator = new(PreTestValidationResult.Permit("UploadData"));
        EcgResistanceContext context = EcgResistanceFakes.CreateContext(
            EcgResistanceDefinition.Instance, plc,
            EcgResistanceFakes.CreateRegistry(plc, instrument), instrument,
            new PreTestValidationPipeline([validator]));
        context.AttachMachine(new RecordingStateMachine());
        List<EcgResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-ECG-OK";

        await context.PollIdleAsync();
        await new EcgResistanceTestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        EcgResistanceSubStationCompletedEventArgs result = Assert.Single(completed);
        Assert.True(result.Result.IsOk);
        Assert.Equal(EcgResistanceOutcome.Ok, result.Result.Outcome);
        Assert.Equal(1, instrument.QueryCount);
        Assert.Contains("DISP:PAGE MEAS", instrument.SentCommands);
        Assert.Contains("SYST:MEASMODE SCAN", instrument.SentCommands);
        Assert.Contains("CHAN1:STAT ON", instrument.SentCommands);
        Assert.Equal(EcgResistanceAddressTable.ResultOk, plc.Words["DM313"]);
        Assert.Equal(EcgResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
        Assert.Equal("EcgResistance", validator.Request?.ModuleId);
    }

    [Fact]
    public void Descriptor_DeclaresStableIdentityAndInstrumentCapabilities()
    {
        EcgResistanceModuleDescriptor descriptor = new();
        TestModuleAttribute attribute = Assert.Single(
            typeof(EcgResistanceModuleDescriptor)
                .GetCustomAttributes(typeof(TestModuleAttribute), false)
                .Cast<TestModuleAttribute>());

        Assert.Equal("EcgResistance", descriptor.ModuleId);
        Assert.Equal("EcgResistance", attribute.ModuleId);
        Assert.Equal(6, attribute.Order);
        Assert.Equal("TH2518A30", Assert.Single(descriptor.Capabilities.AllowedInstrumentTypeIds!));
        Assert.Equal(typeof(EcgResistanceProfileSection), descriptor.ProfileSectionType);
        Assert.True(descriptor.SupportsDeviceDebug);
        Assert.Same(typeof(EcgResistanceStationViewModel), descriptor.StationViewModelType);
    }

    [Fact]
    public void DiRegistration_ResolvesModuleEngineRunnerAndFactory()
    {
        FakePlcClient plc = EcgResistanceFakes.CreatePlc();
        ServiceCollection services = new();
        services.AddSingleton<IProfileManager>(new EcgResistanceFakes.EmptyProfileManager());
        services.AddSingleton<IStateMachineManager>(new StateMachineManager());
        services.AddSingleton<IHardwareRegistry>(EcgResistanceFakes.CreateRegistry(plc));
        services.AddEcgResistanceSystem(EcgResistanceDefinition.Instance, _ => new EcgResistanceEngine());
        using ServiceProvider provider = services.BuildServiceProvider();

        Assert.IsType<EcgResistanceEngine>(provider.GetRequiredKeyedService<IEcgResistanceEngine>("EcgResistance"));
        Assert.NotNull(provider.GetRequiredKeyedService<EcgResistanceSubStationRunner>("EcgResistance"));
        Assert.NotNull(provider.GetRequiredKeyedService<EcgResistanceStateMachineFactory>("EcgResistance"));
        Assert.Same(InstrumentCommandCoordinator.Shared, provider.GetRequiredService<InstrumentCommandCoordinator>());
    }
}
