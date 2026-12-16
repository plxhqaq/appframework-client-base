using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.Integration;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Protocol;
using AppFramework.Module.Capacitance.Testing;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.Capacitance;

public static class CapacitanceStates
{
    public const string Wait = "Wait";
    public const string Testing = "Testing";
}
public static class CapacitanceEvents
{
    public const string Start = "Start";
    public const string Reset = "Reset";
}

public abstract class CapacitanceStateBase(CapacitanceContext context) : IState
{
    protected CapacitanceContext Context { get; } = context ?? throw new ArgumentNullException(nameof(context));
    public abstract string Name { get; }
    public virtual Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public virtual Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
    public abstract Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default);
}

public sealed class CapacitanceWaitState(CapacitanceContext context) : CapacitanceStateBase(context)
{
    public override string Name => CapacitanceStates.Wait;
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        await Context.ReconcilePlcAcknowledgementsAsync().ConfigureAwait(false);
        Context.ErrorMessage = null;
        Context.ClearPendingRuns();
    }
    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default) => Task.CompletedTask;
}

public sealed class CapacitanceTestingState(CapacitanceContext context) : CapacitanceStateBase(context)
{
    public override string Name => CapacitanceStates.Testing;

    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> names = [];
        try
        {
            names = Context.TakePendingRuns();
            if (names.Count == 0) { Context.ReportError("PLC 待测队列为空"); return; }
            Context.TestStartedAt = DateTime.Now;
            CapacitanceProfileSection profile = Context.ResolveRunSettings();
            bool requiresSafetyConfirmation = Context.RequiresSafetyConfirmation(profile);
            IReadOnlyList<SectionValidationError> errors =
            [
                .. CapacitanceSectionValidator.ValidateProfile(profile, Context.Definition, Context.Engine),
                .. CapacitanceSectionValidator.ValidateStation(Context.StationSettings, profile)
            ];
            if (errors.Count > 0)
            {
                string message = "配置无效，禁止触发仪器：" + string.Join(";", errors.Select(e => $"{e.Key}:{e.Member}"));
                foreach (string name in names)
                {
                    CapacitanceSubStation? sub = Context.StationSettings.SubStations.FirstOrDefault(s => s.Name == name);
                    if (sub is not null) await CompleteAsync(sub, profile,
                        CapacitanceEngineSupport.Failure(profile, sub, message, DateTimeOffset.Now)
                            with { SafetyConfirmed = !requiresSafetyConfirmation }, message, cancellationToken).ConfigureAwait(false);
                }
                return;
            }

            foreach (string name in names)
            {
                cancellationToken.ThrowIfCancellationRequested();
                CapacitanceSubStation? sub = Context.StationSettings.SubStations.FirstOrDefault(s => s.Enabled && s.Name == name);
                if (sub is null) continue;
                string barcode = Context.GetBarcode(name);
                Context.SerialNumber = barcode;
                if (Context.IsSafetyFaulted)
                {
                    string message = "安全故障已锁存，禁止后续测试：" + Context.SafetyFault;
                    await CompleteAsync(sub, profile, CapacitanceEngineSupport.Failure(profile, sub,
                        message, DateTimeOffset.Now) with { SerialNumber = barcode, SafetyConfirmed = false },
                        message, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (Context.DeviceResolutionError is not null)
                {
                    string message = Context.DeviceResolutionError;
                    await CompleteAsync(sub, profile, CapacitanceEngineSupport.Failure(profile, sub,
                        message, DateTimeOffset.Now) with { SerialNumber = barcode, SafetyConfirmed = !requiresSafetyConfirmation },
                        message, cancellationToken).ConfigureAwait(false);
                    continue;
                }
                if (Context.RetestLimitGate is { } retestLimitGate)
                {
                    RetestLimitDecision limit = await retestLimitGate
                        .EvaluateAsync(barcode, Context.ModuleId, cancellationToken)
                        .ConfigureAwait(false);
                    if (!limit.IsAllowed)
                    {
                        string message = limit.Message ?? "已达重测限制";
                        await CompleteAsync(sub, profile, CapacitanceEngineSupport.Failure(profile, sub,
                            message, DateTimeOffset.Now) with
                            { SerialNumber = barcode, SafetyConfirmed = !requiresSafetyConfirmation }, message,
                            cancellationToken, rejectKind: ScanRejectKind.RetestLimit).ConfigureAwait(false);
                        continue;
                    }
                }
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
                        await CompleteAsync(sub, profile, CapacitanceEngineSupport.Failure(profile, sub,
                            message, DateTimeOffset.Now) with
                            { SerialNumber = barcode, SafetyConfirmed = !requiresSafetyConfirmation }, message,
                            cancellationToken, rejectKind: ScanRejectKind.OnlineValidation).ConfigureAwait(false);
                        continue;
                    }
                }

                IInstrumentDevice? instrument = Context.ResolveInstrument();
                if (instrument is null || instrument.State != HardwareConnectionState.Connected)
                {
                    await CompleteAsync(sub, profile, CapacitanceEngineSupport.Failure(profile, sub,
                        $"仪器 {instrument?.Name ?? "-"} 未连接", DateTimeOffset.Now) with
                        { SerialNumber = barcode, SafetyConfirmed = !requiresSafetyConfirmation },
                        "仪器未连接", cancellationToken).ConfigureAwait(false);
                    continue;
                }

                try
                {
                    CapacitanceSubStationRunner runner = Context.Runner ?? throw new InvalidOperationException("测试执行器未注入");
                    CapacitanceRunResult result = await runner.RunAsync(profile, sub, instrument,
                        cancellationToken).ConfigureAwait(false);
                    await CompleteAsync(sub, profile, result with { SerialNumber = barcode }, result.Error, cancellationToken,
                        latchSafetyFault: true).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    await CompleteAsync(sub, profile, CapacitanceEngineSupport.Failure(profile, sub, ex.Message, DateTimeOffset.Now,
                        outcome: CapacitanceOutcome.Invalid) with
                        { SerialNumber = barcode, SafetyConfirmed = !requiresSafetyConfirmation }, ex.Message,
                        cancellationToken, latchSafetyFault: true).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (Context.RequiresSafetyConfirmation(Context.ResolveRunSettings()))
                foreach (string name in names) Context.BlockResultReady(name);
            throw;
        }
        finally
        {
            Context.TestFinishedAt = DateTime.Now;
            if (!Context.IsSafetyFaulted && Context.Runner?.IsSafetyFaulted == true
                && Context.RequiresSafetyConfirmation(Context.ResolveRunSettings()))
                Context.LatchSafetyFault("安全故障已锁存：" + Context.Runner.SafetyFault);
            await Context.ReconcilePlcAcknowledgementsAsync().ConfigureAwait(false);
            if (Context.Machine is not { Status: MachineStatus.Stopping })
                await Context.FireEventAsync(CapacitanceEvents.Reset, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private async Task CompleteAsync(CapacitanceSubStation sub, CapacitanceProfileSection profile,
        CapacitanceRunResult result, string? error, CancellationToken cancellationToken, bool latchSafetyFault = false,
        ScanRejectKind? rejectKind = null)
    {
        if (rejectKind is { } kind)
        {
            AppLogger.Warn(
                $"[{Context.StationName}] 子站 {sub.Name} 开工校验未通过（{kind}）：{error}",
                "Capacitance",
                category: LogCategory.Test);
        }

        bool requiresSafetyConfirmation = Context.RequiresSafetyConfirmation(profile);
        if (requiresSafetyConfirmation && !result.SafetyConfirmed)
        {
            if (Context.Runner?.IsSafetyFaulted == true
                || (latchSafetyFault && Context.LatchesSafetyFault(profile)))
                Context.LatchSafetyFault("安全确认失败：" + (result.Error ?? "未知原因"));
            else
                Context.BlockResultReady(sub.Name);
        }
        if (!string.IsNullOrWhiteSpace(error)) Context.ReportError(error);
        var graph = CapacitanceResultComposer.Compose(result, Context.Definition);
        bool plcResultAllowed = !requiresSafetyConfirmation
            || (result.SafetyConfirmed && !Context.IsSafetyFaulted && !Context.IsResultReadyBlocked(sub.Name));
        IPlcWordAccess? words = Context.ResolveWordAccess();
        if (words is not null && Context.HasPlcAcknowledgement(sub.Name))
        {
            CapacitancePlcHandshake handshake = CapacitancePlcHandshake.CreateForStation(words, Context.PlcStationNumber);
            try
            {
                await handshake.WriteResultAsync(result.IsOk ? CapacitanceAddressTable.ResultOk : CapacitanceAddressTable.ResultNg,
                    cancellationToken).ConfigureAwait(false);
                Context.MarkPlcResultWritten(sub.Name);
                if (rejectKind is not null)
                {
                    await handshake.WriteValidationFailAsync(cancellationToken).ConfigureAwait(false);
                }
                if (plcResultAllowed)
                {
                    await handshake.WriteAckAsync(CapacitanceAddressTable.AckResultReady, cancellationToken).ConfigureAwait(false);
                    Context.MarkResultWritten(sub.Name);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { Context.ReportError($"子站 {sub.Name} 结果回写失败：{ex.Message}"); }
        }
        // 开工检查/重测限制拒绝不是一次测试：只回写 PLC NG 并弹窗报警，不合成结果、不落库、不上传。
        if (rejectKind is not null) return;
        Context.SetCurrentResult(graph);
        CapacitanceSubStationCompletedEventArgs args = new(result, graph, sub.Name, result.SerialNumber,
            result.StartedAt.LocalDateTime, result.FinishedAt.LocalDateTime);
        Context.PublishSubStationCompleted(args);
    }
}

public sealed class CapacitanceStateMachineFactory(
    IProfileManager profileManager, IStateMachineManager stateMachineManager,
    IHardwareRegistry hardwareRegistry, CapacitanceSubStationRunner runner,
    CapacitanceDefinition definition, PreTestValidationPipeline? preTestValidation = null,
    IRetestLimitGate? retestLimitGate = null)
{
    public CapacitanceContext CreateStationContext(StationRuntimeRequest request)
    {
        TestProfile? profile = string.IsNullOrWhiteSpace(request.ProfileName) ? null : profileManager.GetProfile(request.ProfileName);
        return new CapacitanceContext(definition, request.StationNumber, request.StationName, request.ProfileName,
            request.InstrumentName, request.PlcClientName, request.ModuleSectionJson, hardwareRegistry)
        {
            Profile = profile,
            Runner = runner,
            Engine = runner.Engine,
            PreTestValidation = preTestValidation,
            RetestLimitGate = retestLimitGate
        };
    }

    public IStateMachine CreateMachine(CapacitanceContext context)
    {
        IStateMachine machine = StateMachineBuilder.Create(context.StationName)
            .AddState(new CapacitanceWaitState(context))
            .AddState(new CapacitanceTestingState(context))
            .AddTransition("Wait.Start", CapacitanceStates.Wait, CapacitanceStates.Testing, CapacitanceEvents.Start)
            .AddTransition("Testing.Reset", CapacitanceStates.Testing, CapacitanceStates.Wait, CapacitanceEvents.Reset)
            .Build();
        context.AttachMachine(machine);
        stateMachineManager.Register(machine);
        return machine;
    }
}
