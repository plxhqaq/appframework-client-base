using AppFramework.Core.Config.Model.Configuration;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Manager;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2518A30.UI.ViewModels;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module;
using AppFramework.Module.InternalResistance;
using AppFramework.Module.InternalResistance.Extensions;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Protocol;
using AppFramework.Module.InternalResistance.States;
using AppFramework.Module.InternalResistance.Testing;
using AppFramework.Module.Integration;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using Microsoft.Extensions.DependencyInjection;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceStateMachineTests
{
    static InternalResistanceStateMachineTests() => ReactiveUiTestInitializer.EnsureInitialized();

    [Fact]
    public async Task TestingState_EmptyQueue_ReportsError_AndDoesNotPublishResult()
    {
        // 手动/扫码启动前未入队时不得把空队列当一次测试跑
        FakePlcClient plc = new();
        InternalResistanceContext context = CreateContext(plc, new FakeRegistry(plc));
        Attach(context, InternalResistanceStates.Wait);
        List<InternalResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);

        await new TestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.Empty(completed);
        Assert.Null(context.TestStartedAt);
        Assert.False(string.IsNullOrWhiteSpace(context.ErrorMessage));
        Assert.Empty(plc.Words); // 未触发任何 PLC 写
    }

    [Fact]
    public async Task TestingState_QueuedSide_RunsInstrument_PublishesOk_AndWritesPlc()
    {
        FakePlcClient plc = new();
        FakeInstrument instrument = new(OkPayload(1, 8));
        FakeRegistry registry = new(plc, instrument);
        await instrument.ConnectAsync();
        InternalResistanceContext context = CreateContext(plc, registry);
        RecordingStateMachine machine = Attach(context, InternalResistanceStates.Wait);
        List<InternalResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-LEFT";

        await context.PollIdleAsync(CancellationToken.None);
        await new TestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        InternalResistanceSubStationCompletedEventArgs result = Assert.Single(completed);
        Assert.Equal("左", result.SubStationName);
        Assert.Equal("SN-LEFT", result.SerialNumber);
        Assert.True(result.Result.IsOk);
        Assert.Equal(8, result.Result.Channels.Count);
        Assert.True(result.Graph.OverallOk);
        Assert.Equal(InternalResistanceAddressTable.ResultOk, plc.Words["DM313"]);
        Assert.Equal(InternalResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
        Assert.Equal(1, instrument.TriggerCount);
        Assert.Contains(InternalResistanceEvents.Reset, machine.Events);
        Assert.NotNull(context.TestStartedAt);
        Assert.NotNull(context.TestFinishedAt);

        // 结果已回写 → 等复位期间同一子站不得再次入队
        await context.PollIdleAsync(CancellationToken.None);
        Assert.Empty(context.TakePendingRuns());
    }

    [Fact]
    public async Task TestingState_InstrumentNotConnected_WritesNg_WithoutInstrumentCommands()
    {
        FakePlcClient plc = new();
        InternalResistanceContext context = CreateContext(plc, new FakeRegistry(plc));
        RecordingStateMachine machine = Attach(context, InternalResistanceStates.Wait);
        List<InternalResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-LEFT";

        await context.PollIdleAsync(CancellationToken.None);
        await new TestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        InternalResistanceSubStationCompletedEventArgs result = Assert.Single(completed);
        Assert.False(result.Result.IsOk);
        Assert.Equal(8, result.Result.Channels.Count);
        Assert.All(result.Result.Channels, c => { Assert.Equal(0, c.Value); Assert.False(c.IsOk); });
        Assert.Equal(0, result.Result.Attempts);
        Assert.Equal(InternalResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal(InternalResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
        Assert.False(string.IsNullOrWhiteSpace(context.ErrorMessage));
        Assert.Contains(InternalResistanceEvents.Reset, machine.Events);
    }

    [Fact]
    public async Task TestingState_InvalidProfile_WritesNg_WithoutTriggeringInstrument()
    {
        // 档案段不合法（无通道）：逐侧回 NG，绝不带着错误配置触发仪器
        FakePlcClient plc = new();
        FakeInstrument instrument = new(OkPayload(1, 8));
        FakeRegistry registry = new(plc, instrument);
        await instrument.ConnectAsync();
        InternalResistanceContext context = CreateContext(plc, registry);
        Attach(context, InternalResistanceStates.Wait);
        List<InternalResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-LEFT";

        await context.PollIdleAsync(CancellationToken.None);
        context.Profile = Profile(new InternalResistanceProfileSection { ChannelCount = 16, Channels = [] });
        await new TestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.Single(completed);
        Assert.Equal(InternalResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal(InternalResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
        Assert.Equal(0, instrument.TriggerCount);
        Assert.Empty(instrument.SentCommands);
        Assert.False(string.IsNullOrWhiteSpace(context.ErrorMessage));
    }

    [Fact]
    public async Task TestingState_StartworkRejected_WritesNg_WithoutInstrumentCommands()
    {
        FakePlcClient plc = new();
        FakeInstrument instrument = new(OkPayload(1, 8));
        await instrument.ConnectAsync();
        RecordingValidator validator = new(PreTestValidationResult.Reject("UploadData", "20", "工装未就绪"));
        PreTestValidationPipeline pipeline = new([validator]);
        InternalResistanceContext context = CreateContext(plc, new FakeRegistry(plc, instrument), pipeline);
        Attach(context, InternalResistanceStates.Wait);
        List<InternalResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-START-NG";

        await context.PollIdleAsync(CancellationToken.None);
        await new TestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        // 开工检查拒绝不是一次测试：只回写 PLC NG，不合成结果（不落库、不上传）。
        Assert.Empty(completed);
        Assert.Equal(0, instrument.TriggerCount);
        Assert.Empty(instrument.SentCommands);
        Assert.Equal(InternalResistanceAddressTable.ResultNg, plc.Words["DM313"]);
        Assert.Equal((ushort)1, plc.Words["DM314"]);
        Assert.Contains("工装未就绪", context.ErrorMessage);
        Assert.Equal(InternalResistanceContext.ModuleIdValue, validator.Request?.ModuleId);
        Assert.Equal("SN-START-NG", validator.Request?.SerialNumber);
    }

    [Fact]
    public async Task TestingState_StartworkPermitted_RunsInstrument()
    {
        FakePlcClient plc = new();
        FakeInstrument instrument = new(OkPayload(1, 8));
        await instrument.ConnectAsync();
        RecordingValidator validator = new(PreTestValidationResult.Permit("UploadData"));
        InternalResistanceContext context = CreateContext(plc, new FakeRegistry(plc, instrument), new PreTestValidationPipeline([validator]));
        Attach(context, InternalResistanceStates.Wait);
        List<InternalResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-START-OK";

        await context.PollIdleAsync(CancellationToken.None);
        await new TestingState(context).ExecuteAsync(new TestStateContext(), CancellationToken.None);

        Assert.True(Assert.Single(completed).Result.IsOk);
        Assert.Equal(1, instrument.TriggerCount);
        Assert.Equal(InternalResistanceAddressTable.ResultOk, plc.Words["DM313"]);
        Assert.Equal(InternalResistanceContext.ModuleIdValue, validator.Request?.ModuleId);
    }

    [Fact]
    public async Task Reset_ClearsStalePendingRuns_AndWaitStateClearsError()
    {
        FakePlcClient plc = new();
        InternalResistanceContext context = CreateContext(plc, new FakeRegistry(plc));
        Attach(context, InternalResistanceStates.Wait);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "SN-LEFT";

        // 入队后未启动即复位：队列与条码都不得残留到下一轮
        await context.PollIdleAsync(CancellationToken.None);
        Assert.Equal(new[] { "左" }, context.TakePendingRuns());
        await context.ClearSerialNumberAndResetAsync();
        Assert.Empty(context.TakePendingRuns());
        Assert.Equal(string.Empty, context.GetBarcode("左"));

        // 回到待机：清错误 + 清残留队列；没有新的 PLC 请求不得重新入队
        plc.Words["DM301"] = 0;
        plc.Words["DM310"] = 0; // PLC 取走上一轮应答
        await context.PollIdleAsync(CancellationToken.None);
        Assert.Empty(context.TakePendingRuns());
        context.ErrorMessage = "上一轮错误";
        await new WaitState(context).OnEnterAsync(new TestStateContext(), CancellationToken.None);
        Assert.Null(context.ErrorMessage);
        Assert.Empty(context.TakePendingRuns());
        Assert.Equal(string.Empty, context.GetBarcode("左"));

        plc.Words["DM301"] = 1;
        await context.PollIdleAsync(CancellationToken.None);
        Assert.Equal(new[] { "左" }, context.TakePendingRuns());
    }

    [Fact]
    public async Task Factory_And_Di_RegisterStatesMachine_AndRunRoundTrip()
    {
        FakePlcClient plc = new();
        ServiceCollection services = new();
        services.AddSingleton<IProfileManager>(new FakeProfileManager());
        services.AddSingleton<IStateMachineManager>(new StateMachineManager());
        services.AddSingleton<IHardwareRegistry>(new FakeRegistry(plc));
        services.AddInternalResistanceSystem();
        using ServiceProvider provider = services.BuildServiceProvider();

        InstrumentCommandCoordinator coordinator = provider.GetRequiredService<InstrumentCommandCoordinator>();
        Assert.Same(coordinator, provider.GetRequiredService<InstrumentCommandCoordinator>());
        Assert.Same(InstrumentCommandCoordinator.Shared, coordinator);
        Assert.NotNull(provider.GetRequiredService<InternalResistanceSubStationRunner>());
        InternalResistanceStateMachineFactory factory = provider.GetRequiredService<InternalResistanceStateMachineFactory>();

        InternalResistanceContext context = factory.CreateStationContext(
            new StationRuntimeRequest("电阻工位", 1, "P1", null, "PLC1", string.Empty)
            {
                RootServices = provider
            });
        Assert.NotNull(context.Profile);
        Assert.Equal(16, context.ResolveRunSettings().ChannelCount);
        Assert.NotNull(context.Runner);

        IStateMachine machine = factory.CreateMachine(context);
        Assert.Same(machine, context.Machine);
        Assert.Same(machine, provider.GetRequiredService<IStateMachineManager>().GetOrDefault("电阻工位"));

        List<InternalResistanceSubStationCompletedEventArgs> completed = [];
        context.SubStationCompleted += (_, e) => completed.Add(e);
        await machine.StartAsync(InternalResistanceStates.Wait);
        try
        {
            Assert.Contains(InternalResistanceEvents.Start, machine.GetAvailableEvents());

            // 待机轮询入队 → Start → Testing（无仪器 → NG）→ Reset → 回 Wait
            plc.Words["DM301"] = 1;
            plc.Strings["DM320"] = "SN-FSM";
            await context.PollIdleAsync(CancellationToken.None);

            await WaitUntilAsync(() => completed.Count == 1);
            await WaitUntilAsync(() => machine.CurrentState == InternalResistanceStates.Wait);

            Assert.Equal(InternalResistanceAddressTable.ResultNg, plc.Words["DM313"]);
            Assert.Equal(InternalResistanceAddressTable.AckResultReady, plc.Words["DM310"]);
            Assert.Empty(context.TakePendingRuns());
            Assert.True(context.IsIdle);
        }
        finally
        {
            await machine.StopAsync();
        }
    }

    [Fact]
    public async Task SubmitSerialNumberAsync_InWait_DoesNotQueueOrStart()
    {
        // 站级单码提交不是本模块支持路径：只记挂起条码，不入队、不触发 Start、不写 PLC
        FakePlcClient plc = new();
        InternalResistanceContext context = CreateContext(plc, new FakeRegistry(plc));
        RecordingStateMachine machine = Attach(context, InternalResistanceStates.Wait);

        await context.SubmitSerialNumberAsync("SN1");

        Assert.Equal(InternalResistanceStates.Wait, machine.CurrentState);
        Assert.DoesNotContain(InternalResistanceEvents.Start, machine.Events);
        Assert.Empty(context.TakePendingRuns());
        Assert.Empty(plc.Words);
        Assert.Equal("SN1", context.PendingBarcode);
    }

    [Fact]
    public async Task TestingState_ThrowingSubStationCompletedSubscriber_WritesPlc_AndReturnsToWait()
    {
        // 结果订阅者抛异常不得让工位永久停在 Testing：Reset 必达，PLC 仍拿到本侧结果
        FakePlcClient plc = new();
        ServiceCollection services = new();
        services.AddSingleton<IProfileManager>(new FakeProfileManager());
        services.AddSingleton<IStateMachineManager>(new StateMachineManager());
        services.AddSingleton<IHardwareRegistry>(new FakeRegistry(plc));
        services.AddInternalResistanceSystem();
        using ServiceProvider provider = services.BuildServiceProvider();

        InternalResistanceStateMachineFactory factory =
            provider.GetRequiredService<InternalResistanceStateMachineFactory>();
        InternalResistanceContext context = factory.CreateStationContext(
            new StationRuntimeRequest("电阻工位", 1, "P1", null, "PLC1", string.Empty)
            {
                RootServices = provider
            });
        bool subscriberThrew = false;
        context.SubStationCompleted += (_, _) =>
        {
            subscriberThrew = true;
            throw new InvalidOperationException("订阅者异常");
        };
        IStateMachine machine = factory.CreateMachine(context);
        await machine.StartAsync(InternalResistanceStates.Wait);
        try
        {
            plc.Words["DM301"] = 1;
            plc.Strings["DM320"] = "SN-THROW";
            await context.PollIdleAsync(CancellationToken.None);

            await WaitUntilAsync(() =>
                plc.Words.GetValueOrDefault("DM310") == InternalResistanceAddressTable.AckResultReady
                && machine.CurrentState == InternalResistanceStates.Wait);

            Assert.True(subscriberThrew);
            Assert.Equal(InternalResistanceAddressTable.ResultNg, plc.Words["DM313"]);
            Assert.Equal(InternalResistanceStates.Wait, machine.CurrentState);
            Assert.True(context.IsIdle);
        }
        finally
        {
            await machine.StopAsync();
        }
    }

    [Fact]
    public async Task RealFsm_StopDuringFirstOfTwoSides_ReconcilesBothAcknowledgedSides()
    {
        FakePlcClient plc = new();
        FakeInstrument instrument = new(OkPayload(1, 16)) { BlockTrigger = true };
        ServiceCollection services = new();
        services.AddSingleton<IProfileManager>(new FakeProfileManager());
        services.AddSingleton<IStateMachineManager>(new StateMachineManager());
        services.AddSingleton<IHardwareRegistry>(new FakeRegistry(plc, instrument));
        services.AddInternalResistanceSystem();
        using ServiceProvider provider = services.BuildServiceProvider();
        InternalResistanceStateMachineFactory factory = provider.GetRequiredService<InternalResistanceStateMachineFactory>();
        InternalResistanceContext context = factory.CreateStationContext(
            new StationRuntimeRequest("电阻工位", 1, "P1", null, "PLC1", string.Empty) { RootServices = provider });
        AddSecondStation(context);
        context.Profile = Profile(EnabledProfile());
        await instrument.ConnectAsync();
        IStateMachine machine = factory.CreateMachine(context);
        await machine.StartAsync(InternalResistanceStates.Wait);
        plc.Words["DM301"] = 1;
        plc.Words["DM501"] = 1;
        plc.Strings["DM320"] = "L";
        plc.Strings["DM520"] = "R";
        await context.PollIdleAsync();
        await instrument.TriggerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        plc.Words["DM301"] = 0;
        plc.Words["DM501"] = 0;

        await machine.StopAsync();

        Assert.Equal((ushort)0, plc.Words["DM310"]);
        Assert.Equal((ushort)0, plc.Words["DM510"]);
        Assert.Equal((ushort)0, plc.Words["DM313"]);
        Assert.Equal((ushort)0, plc.Words["DM513"]);
        Assert.Equal(1, instrument.TriggerCount);
    }

    [Fact]
    public async Task RealFsm_ResetDuringTesting_ReconcilesOutstandingSides()
    {
        FakePlcClient plc = new();
        FakeInstrument instrument = new(OkPayload(1, 16)) { BlockTrigger = true };
        ServiceCollection services = new();
        services.AddSingleton<IProfileManager>(new FakeProfileManager());
        services.AddSingleton<IStateMachineManager>(new StateMachineManager());
        services.AddSingleton<IHardwareRegistry>(new FakeRegistry(plc, instrument));
        services.AddInternalResistanceSystem();
        using ServiceProvider provider = services.BuildServiceProvider();
        InternalResistanceStateMachineFactory factory = provider.GetRequiredService<InternalResistanceStateMachineFactory>();
        InternalResistanceContext context = factory.CreateStationContext(
            new StationRuntimeRequest("电阻工位", 1, "P1", null, "PLC1", string.Empty) { RootServices = provider });
        AddSecondStation(context);
        context.Profile = Profile(EnabledProfile());
        await instrument.ConnectAsync();
        IStateMachine machine = factory.CreateMachine(context);
        await machine.StartAsync(InternalResistanceStates.Wait);
        plc.Words["DM301"] = 1;
        plc.Words["DM501"] = 1;
        plc.Strings["DM320"] = "L";
        plc.Strings["DM520"] = "R";
        await context.PollIdleAsync();
        await instrument.TriggerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        plc.Words["DM301"] = 0;
        plc.Words["DM501"] = 0;

        await context.ClearSerialNumberAndResetAsync();
        await WaitUntilAsync(() => machine.CurrentState == InternalResistanceStates.Wait);

        Assert.Equal((ushort)0, plc.Words["DM310"]);
        Assert.Equal((ushort)0, plc.Words["DM510"]);
        await machine.StopAsync();
    }

    [Fact]
    public async Task RealFsm_ResetCleanupWriteFailure_IsRecoveredBeforeWaitAndAcceptsNextStart()
    {
        FakePlcClient plc = new();
        FakeInstrument instrument = new(OkPayload(1, 16)) { BlockTrigger = true };
        ServiceCollection services = new();
        services.AddSingleton<IProfileManager>(new FakeProfileManager());
        services.AddSingleton<IStateMachineManager>(new StateMachineManager());
        services.AddSingleton<IHardwareRegistry>(new FakeRegistry(plc, instrument));
        services.AddInternalResistanceSystem();
        using ServiceProvider provider = services.BuildServiceProvider();
        InternalResistanceStateMachineFactory factory = provider.GetRequiredService<InternalResistanceStateMachineFactory>();
        InternalResistanceContext context = factory.CreateStationContext(
            new StationRuntimeRequest("电阻工位", 1, "P1", null, "PLC1", string.Empty) { RootServices = provider });
        AddSecondStation(context);
        context.Profile = Profile(EnabledProfile());
        await instrument.ConnectAsync();
        IStateMachine machine = factory.CreateMachine(context);
        await machine.StartAsync(InternalResistanceStates.Wait);
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "L";
        await context.PollIdleAsync();
        await instrument.TriggerStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        plc.Words["DM301"] = 0;
        plc.ThrowOnceOnWrite.Add("DM310");

        await context.ClearSerialNumberAndResetAsync();
        await WaitUntilAsync(() => machine.CurrentState == InternalResistanceStates.Wait);
        Assert.Equal((ushort)0, plc.Words["DM310"]);
        Assert.Equal((ushort)0, plc.Words["DM313"]);

        plc.Words["DM301"] = 1;
        await context.PollIdleAsync();
        Assert.Equal((ushort)2, plc.Words["DM310"]);
        Assert.Equal(new[] { "左" }, context.TakePendingRuns());
        await machine.StopAsync();
    }

    [Theory]
    [InlineData("DM313")]
    [InlineData("DM310")]
    public async Task Poll_EmptyBarcodePartialWriteFailure_RecoversResultThenAcceptsNextStart(string failedAddress)
    {
        FakePlcClient plc = new();
        InternalResistanceStationSection station = new() { TimestampFallbackWhenBarcodeEmpty = false };
        InternalResistanceContext context = new(1, "电阻工位", "P1", null, "PLC1",
            InternalResistanceStationSectionSerializer.Serialize(station), new FakeRegistry(plc));
        plc.Words["DM301"] = 1;
        plc.FailWriteOnOccurrence[failedAddress] = failedAddress == "DM310" ? 2 : 1;

        await context.PollIdleAsync();
        Assert.Equal((ushort)2, plc.Words.GetValueOrDefault("DM310"));
        await context.PollIdleAsync();
        Assert.Equal((ushort)2, plc.Words["DM313"]);
        Assert.Equal((ushort)1, plc.Words["DM310"]);

        plc.Words["DM301"] = 0;
        plc.Words["DM310"] = 0;
        await context.PollIdleAsync();
        plc.Words["DM301"] = 1;
        plc.Strings["DM320"] = "NEXT";
        await context.PollIdleAsync();
        Assert.Equal(new[] { "工位1" }, context.TakePendingRuns());
        Assert.Equal((ushort)2, plc.Words["DM310"]);
    }

    [Fact]
    public async Task StartFromIdle_WithManualBarcode_QueuesEnabledSidesAndFiresStart()
    {
        FakePlcClient plc = new();
        RecordingStateMachine machine = new(InternalResistanceStates.Wait);
        InternalResistanceContext context = CreateContext(plc, new FakeRegistry(plc));
        context.AttachMachine(machine);
        context.SetPendingBarcode("MANUAL");

        await context.StartFromIdleAsync();

        Assert.Contains(InternalResistanceEvents.Start, machine.Events);
        Assert.Equal("MANUAL", context.GetBarcode("左"));
        Assert.Equal("MANUAL", context.GetBarcode("右"));
        Assert.Equal(["左", "右"], context.TakePendingRuns());
        Assert.Empty(plc.Words);
    }

    [Fact]
    public async Task StartFromIdle_WithoutPendingBarcode_ThrowsAndDoesNotQueue()
    {
        FakePlcClient plc = new();
        RecordingStateMachine machine = new(InternalResistanceStates.Wait);
        InternalResistanceContext context = CreateContext(plc, new FakeRegistry(plc));
        context.AttachMachine(machine);

        await Assert.ThrowsAsync<InvalidOperationException>(() => context.StartFromIdleAsync());

        Assert.Empty(context.TakePendingRuns());
        Assert.DoesNotContain(InternalResistanceEvents.Start, machine.Events);
    }

    [Fact]
    public async Task Th2518Console_UsesSameCoordinator_AndCannotSendWhileRunnerOwnsGate()
    {
        FakeInstrument instrument = new("OK");
        await instrument.ConnectAsync();
        InstrumentCommandCoordinator coordinator = new();
        using Th2518A30ConsoleViewModel console = new(instrument, instrument, coordinator);
        TaskCompletionSource release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> runner = coordinator.ExecuteAsync(instrument, async token =>
        {
            await release.Task.WaitAsync(token);
            return true;
        });
        Task consoleCommand = console.QueryCommand.Execute().FirstAsync().ToTask().WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(50);
        Assert.Equal(0, instrument.TriggerCount);
        Assert.False(consoleCommand.IsCompleted);
        release.SetResult();
        await runner;
        await consoleCommand;
        Assert.Equal(1, instrument.TriggerCount);
    }

    private static InternalResistanceProfileSection EnabledProfile()
    {
        InternalResistanceProfileSection profile = new();
        foreach (InternalResistanceChannelConfig channel in profile.Channels) channel.Enabled = true;
        return profile;
    }

    private static InternalResistanceContext CreateContext(FakePlcClient plc, FakeRegistry registry,
        PreTestValidationPipeline? preTestValidation = null)
        => new(
            stationNumber: 1,
            stationName: "电阻工位",
            profileName: "P1",
            instrumentName: string.Empty,
            plcName: "PLC1",
            moduleSectionJson: LegacyTwoStationSectionJson(),
            hardwareRegistry: registry)
        {
            Profile = Profile(EnabledProfile()),
            Runner = new InternalResistanceSubStationRunner(new SemaphoreSlim(1, 1)),
            PreTestValidation = preTestValidation
        };

    private static string LegacyTwoStationSectionJson()
    {
        InternalResistanceStationSection station = new();
        station.SubStations.Clear();
        station.SubStations.Add(new InternalResistanceSubStation
        {
            Name = "左",
            AddressStart = 300,
            FirstChannel = 1,
            ChannelCount = 8,
        });
        station.SubStations.Add(new InternalResistanceSubStation
        {
            Name = "右",
            AddressStart = 500,
            FirstChannel = 9,
            ChannelCount = 8,
        });
        return InternalResistanceStationSectionSerializer.Serialize(station);
    }

    private static void AddSecondStation(InternalResistanceContext context)
    {
        context.StationSettings.SubStations[0].Name = "左";
        context.StationSettings.SubStations.Add(new InternalResistanceSubStation
        {
            Name = "右",
            AddressStart = 500,
            FirstChannel = 9,
            ChannelCount = 8,
        });
    }

    private static TestProfile Profile(InternalResistanceProfileSection section)
        => new() { ProfileName = "P1", ModuleId = InternalResistanceContext.ModuleIdValue, ModuleSection = section };

    private static RecordingStateMachine Attach(InternalResistanceContext context, string state)
    {
        RecordingStateMachine machine = new(state);
        context.AttachMachine(machine);
        return machine;
    }

    private static string OkPayload(int firstChannel, int lastChannel)
        => string.Join(';', Enumerable.Range(firstChannel, lastChannel - firstChannel + 1)
            .Select(id => $"CH{id},100,+01"));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("等待状态机转换超时");
            }
            await Task.Delay(20);
        }
    }

    /// <summary>只承载状态/事件记录的假状态机（不跑线程，避免计时敏感）。</summary>
    private sealed class RecordingStateMachine(string state) : IStateMachine
    {
        public string CurrentState { get; set; } = state;

        public List<string> Events { get; } = [];

        public string Name => "IR1";

        public MachineStatus Status => MachineStatus.Stopped;

        public string? LastError => null;

        public IStateMachineContext Context => throw new NotSupportedException();

        public event EventHandler<string>? StateChanged { add { } remove { } }

        public event EventHandler<StateMachineFaultedEventArgs>? Faulted { add { } remove { } }

        public Task StartAsync(string initialState, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public Task TriggerEventAsync(string eventName, CancellationToken cancellationToken = default)
        {
            Events.Add(eventName);
            return Task.CompletedTask;
        }

        public IReadOnlyList<string> GetAvailableEvents() => [];

        public void Dispose()
        {
        }
    }

    private sealed class RecordingValidator(PreTestValidationResult result) : IPreTestValidator
    {
        public string ValidatorId => "Recording";
        public bool IsEnabled => true;
        public PreTestValidationRequest? Request { get; private set; }

        public Task<PreTestValidationResult> ValidateAsync(PreTestValidationRequest request,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(result);
        }
    }

    private sealed class TestStateContext : IStateMachineContext
    {
        private readonly Dictionary<string, object> _parameters = new(StringComparer.Ordinal);

        public string StationName => "电阻工位";

        public string CurrentState => string.Empty;

        public IDictionary<string, object> Parameters => _parameters;

        public CancellationToken CancellationToken => CancellationToken.None;

        public T? GetParameter<T>(string key)
            => _parameters.TryGetValue(key, out object? value) && value is T typed ? typed : default;

        public void SetParameter(string key, object value) => _parameters[key] = value;
    }

    /// <summary>极简注册表：按类别与名称查找设备。</summary>
    private sealed class FakeRegistry : IHardwareRegistry
    {
        private readonly List<IHardwareDevice> _devices;

        public FakeRegistry(params IHardwareDevice[] devices) => _devices = [.. devices];

        public IReadOnlyList<IHardwareDevice> Devices => _devices.AsReadOnly();

        public event EventHandler<IHardwareDevice>? DeviceAdded { add { } remove { } }

        public event EventHandler<IHardwareDevice>? DeviceRemoved { add { } remove { } }

        public void Register(IHardwareDevice device) => _devices.Add(device);

        public bool Unregister(HardwareCategory category, string name) => false;

        public IHardwareDevice? Get(HardwareCategory category, string name)
            => _devices.FirstOrDefault(d => d.Category == category && d.Name == name);
    }

    /// <summary>假仪器：TRIG 返回脚本化读数，其余命令只记录。</summary>
    private sealed class FakeInstrument(string payload) : HardwareDeviceBase("TH2518A30-1", "TH2518A30", "TEST_Display", HardwareCategory.Instrument), IInstrumentDevice
    {
        public List<string> SentCommands { get; } = [];

        public int TriggerCount { get; private set; }
        public bool BlockTrigger { get; init; }
        public TaskCompletionSource TriggerStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public async Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
        {
            TriggerCount++;
            TriggerStarted.TrySetResult();
            if (BlockTrigger) await Task.Delay(Timeout.Infinite, cancellationToken);
            return payload;
        }

        public Task SendAsync(string command, CancellationToken cancellationToken = default)
        {
            SentCommands.Add(command);
            return Task.CompletedTask;
        }

        public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived
        {
            add { }
            remove { }
        }
    }

    /// <summary>最小假 PLC：整字读写落字典，业务方法一律占位。</summary>
    private sealed class FakePlcClient : HardwareDeviceBase, IPlcClient
    {
        public FakePlcClient() : base("PLC1", HardwareDeviceTypes.KeyenceMc, "TestPlc", HardwareCategory.Plc)
        {
        }

        public Dictionary<string, ushort> Words { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> Strings { get; } = new(StringComparer.Ordinal);
        public HashSet<string> ThrowOnceOnWrite { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, int> FailWriteOnOccurrence { get; } = new(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _writeCounts = new(StringComparer.Ordinal);

        public bool IsConnected => false;

        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
        {
            if (typeof(T) == typeof(ushort))
            {
                return Task.FromResult((T)(object)Words.GetValueOrDefault(address));
            }
            if (typeof(T) == typeof(string))
            {
                return Task.FromResult((T)(object)Strings.GetValueOrDefault(address, string.Empty));
            }
            throw new NotSupportedException();
        }

        public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
        {
            int occurrence = _writeCounts.GetValueOrDefault(address) + 1;
            _writeCounts[address] = occurrence;
            if (ThrowOnceOnWrite.Remove(address)
                || (FailWriteOnOccurrence.TryGetValue(address, out int failAt) && occurrence == failAt))
                throw new InvalidOperationException($"写 {address} 失败（模拟）");
            if (value is ushort word)
            {
                Words[address] = word;
                return Task.CompletedTask;
            }
            throw new NotSupportedException();
        }

        public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        protected override void Dispose(bool disposing)
        {
        }
    }

    /// <summary>最小档案管理器：只按名称返回固定档案。</summary>
    private sealed class FakeProfileManager : IProfileManager
    {
        public event EventHandler? ProfilesChanged { add { } remove { } }

        public string ProfilesDirectory => string.Empty;

        public IReadOnlyList<string> GetAllProfileNames() => ["P1"];

        public IReadOnlyList<string> GetProfileNamesByModule(string moduleId) => ["P1"];

        public IReadOnlyList<TestProfile> GetProfilesByModule(string moduleId) => [Profile(EnabledProfile())];

        public TestProfile? GetProfile(string name)
            => string.Equals(name, "P1", StringComparison.Ordinal) ? Profile(EnabledProfile()) : null;

        public void SaveProfile(TestProfile profile) => throw new NotSupportedException();

        public TestProfile Create(string moduleId, string name) => throw new NotSupportedException();

        public bool DeleteProfile(string name) => throw new NotSupportedException();

        public bool Exists(string name) => string.Equals(name, "P1", StringComparison.Ordinal);

        public IReadOnlyList<TestProfile> ReadProfilesFromFile(string filePath) => throw new NotSupportedException();

        public void ExportProfilesToFile(IReadOnlyList<string> names, string filePath) => throw new NotSupportedException();
    }
}
