using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.Integration;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.Protocol;
using AppFramework.Module.ResistanceTest.Testing;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.ResistanceTest;

public static class ResistanceTestStates
{
    public const string Wait = "Wait";
    public const string Testing = "Testing";
}
public static class ResistanceTestEvents
{
    public const string Start = "Start";
    public const string Reset = "Reset";
}

public abstract class ResistanceTestStateBase(ResistanceTestContext context) : IState
{
    protected ResistanceTestContext Context { get; } = context ?? throw new ArgumentNullException(nameof(context));
    public abstract string Name { get; }
    public virtual Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public virtual Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public abstract Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default);
}

public sealed class ResistanceTestWaitState(ResistanceTestContext context) : ResistanceTestStateBase(context)
{
    public override string Name => ResistanceTestStates.Wait;
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        await Context.ReconcilePlcAcknowledgementsAsync().ConfigureAwait(false);
        Context.ErrorMessage = null;
        Context.ClearPendingRuns();
    }
    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class ResistanceTestTestingState(ResistanceTestContext context) : ResistanceTestStateBase(context)
{
    public override string Name => ResistanceTestStates.Testing;

    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            IReadOnlyList<string> names = Context.TakePendingRuns();
            if (names.Count == 0) { Context.ReportError("PLC 待测队列为空"); return; }
            Context.TestStartedAt = DateTime.Now;
            ResistanceTestProfileSection profile = Context.ResolveRunSettings();
            IReadOnlyList<SectionValidationError> errors =
            [
                .. ResistanceTestSectionValidator.ValidateProfile(profile, Context.Definition),
                .. ResistanceTestSectionValidator.ValidateStation(Context.StationSettings, profile)
            ];
            if (errors.Count > 0)
            {
                string message = "配置无效，禁止触发仪器：" + string.Join(";", errors.Select(e => $"{e.Key}:{e.Member}"));
                foreach (string name in names)
                {
                    ResistanceTestSubStation? sub = Context.StationSettings.SubStations.FirstOrDefault(s => s.Name == name);
                    if (sub is not null) await CompleteAsync(sub,
                        ResistanceTestEngineSupport.Failure(profile, sub, message, DateTimeOffset.Now), message, cancellationToken).ConfigureAwait(false);
                }
                return;
            }

            foreach (string name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                ResistanceTestSubStation? sub = Context.StationSettings.SubStations.FirstOrDefault(s => s.Enabled && s.Name == name);
                if (sub is null) continue;
                string barcode = Context.GetBarcode(name);
                Context.SerialNumber = barcode;
                if (Context.PreTestValidation is { } pipeline)
                {
                    PreTestValidationResult decision = await pipeline.ValidateAsync(
                        new PreTestValidationRequest(
                            $"{Context.StationNumber}#工位",
                            Context.StationName,
                            barcode)
                        {
                            ModuleId = Context.ModuleId
                        },
                        cancellationToken).ConfigureAwait(false);
                    if (!decision.IsPermitted)
                    {
                        string message = string.IsNullOrWhiteSpace(decision.ValidatorId)
                            ? decision.Message ?? "开工检查未通过"
                            : $"{decision.ValidatorId}: {decision.Message}";
                        await CompleteAsync(sub, ResistanceTestEngineSupport.Failure(profile, sub,
                            message, DateTimeOffset.Now) with { SerialNumber = barcode }, message,
                            cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }

                IInstrumentDevice? instrument = Context.ResolveInstrument();
                if (instrument is null || instrument.State != HardwareConnectionState.Connected)
                {
                    await CompleteAsync(sub, ResistanceTestEngineSupport.Failure(profile, sub,
                        $"仪器 {instrument?.Name ?? "-"} 未连接", DateTimeOffset.Now), "仪器未连接", cancellationToken).ConfigureAwait(false);
                    continue;
                }

                bool fixtureConnected = false;
                try
                {
                    if (Context.Definition.EngineKind == ResistanceTestEngineKind.Keithley2602)
                    {
                        if (Context.SafetyFixture is null || !await Context.SafetyFixture.IsSafeAsync(cancellationToken).ConfigureAwait(false))
                            throw new InvalidOperationException("未配置或未确认真实绝缘安全夹具，禁止加压");
                        await Context.SafetyFixture.ConnectAsync(cancellationToken).ConfigureAwait(false);
                        fixtureConnected = true;
                    }
                    ResistanceTestSubStationRunner runner = Context.Runner ?? throw new InvalidOperationException("测试执行器未注入");
                    ResistanceTestRunResult result = await runner.RunAsync(profile, sub, instrument,
                        cancellationToken, Context.StationSettings.NgRetryCount).ConfigureAwait(false);
                    await CompleteAsync(sub, result with { SerialNumber = barcode }, result.Error, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    await CompleteAsync(sub, ResistanceTestEngineSupport.Failure(profile, sub, ex.Message, DateTimeOffset.Now,
                        outcome: ResistanceTestOutcome.Invalid) with { SerialNumber = barcode }, ex.Message, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    if (fixtureConnected && Context.SafetyFixture is not null)
                    {
                        try
                        {
                            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
                            await Context.SafetyFixture.DisconnectAndDischargeAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
                        }
                        catch (Exception ex) { Context.ReportError($"绝缘安全夹具断开/放电失败：{ex.Message}"); }
                    }
                }
            }
        }
        finally
        {
            Context.TestFinishedAt = DateTime.Now;
            await Context.ReconcilePlcAcknowledgementsAsync().ConfigureAwait(false);
            if (Context.Machine is not { Status: MachineStatus.Stopping })
                await Context.FireEventAsync(ResistanceTestEvents.Reset, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task CompleteAsync(ResistanceTestSubStation sub, ResistanceTestRunResult result,
        string? error, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(error)) Context.ReportError(error);
        var graph = ResistanceTestResultComposer.Compose(result, Context.Definition);
        IPlcWordAccess? words = Context.ResolveWordAccess();
        if (words is not null && Context.HasPlcAcknowledgement(sub.Name))
        {
            ResistanceTestPlcHandshake handshake = new(words, sub.AddressStart);
            try
            {
                await handshake.WriteResultAsync(result.IsOk ? ResistanceTestAddressTable.ResultOk : ResistanceTestAddressTable.ResultNg,
                    cancellationToken).ConfigureAwait(false);
                Context.MarkPlcResultWritten(sub.Name);
                await handshake.WriteAckAsync(ResistanceTestAddressTable.AckResultReady, cancellationToken).ConfigureAwait(false);
                Context.MarkResultWritten(sub.Name);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Context.ReportError($"子站 {sub.Name} 结果回写失败：{ex.Message}"); }
        }
        Context.SetCurrentResult(graph);
        ResistanceTestSubStationCompletedEventArgs args = new(result, graph, sub.Name, result.SerialNumber,
            result.StartedAt.LocalDateTime, result.FinishedAt.LocalDateTime);
        Context.PublishSubStationCompleted(args);
    }
}

public sealed class ResistanceTestStateMachineFactory(
    IProfileManager profileManager, IStateMachineManager stateMachineManager,
    IHardwareRegistry hardwareRegistry, ResistanceTestSubStationRunner runner,
    ResistanceTestDefinition definition, IInsulationSafetyFixture? safetyFixture = null,
    PreTestValidationPipeline? preTestValidation = null)
{
    public ResistanceTestContext CreateStationContext(StationRuntimeRequest request)
    {
        TestProfile? profile = string.IsNullOrWhiteSpace(request.ProfileName) ? null : profileManager.GetProfile(request.ProfileName);
        return new ResistanceTestContext(definition, request.StationNumber, request.StationName, request.ProfileName,
            request.InstrumentName, request.PlcClientName, request.ModuleSectionJson, hardwareRegistry)
        { Profile = profile, Runner = runner, SafetyFixture = safetyFixture, PreTestValidation = preTestValidation };
    }

    public IStateMachine CreateMachine(ResistanceTestContext context)
    {
        IStateMachine machine = StateMachineBuilder.Create(context.StationName)
            .AddState(new ResistanceTestWaitState(context))
            .AddState(new ResistanceTestTestingState(context))
            .AddTransition("Wait.Start", ResistanceTestStates.Wait, ResistanceTestStates.Testing, ResistanceTestEvents.Start)
            .AddTransition("Testing.Reset", ResistanceTestStates.Testing, ResistanceTestStates.Wait, ResistanceTestEvents.Reset)
            .Build();
        context.AttachMachine(machine);
        stateMachineManager.Register(machine);
        return machine;
    }
}
