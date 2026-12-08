// ============================================================================
//  文件：ScanStepStateBase.cs
//  说明：扫码工步共享状态基类。统一负责条码清洗、空码/NoRead 过滤、档案规则、
//        外部准入校验（ModuleId 自动注入、fail-closed）、超时文案与轮询节拍；
//        模块只实现 IScanStepHost 的钩子（成功动作/失败动作），特殊时序不受约束。
//        与 S1 的 ScanCodeValidationService 等价语义：空规则放行、非法正则拒绝、
//        未接集成层放行。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.Integration;

/// <summary>
/// 扫码工步状态基类。ExecuteAsync 驻留轮询挂起条码，校验通过后交给宿主执行成功钩子；
/// 拒绝或超时交给宿主执行回退钩子。基类不写 PLC、不发模块事件。
/// </summary>
/// <typeparam name="THost">工位宿主（模块上下文）</typeparam>
public abstract class ScanStepStateBase<THost> : IState
    where THost : IScanStepHost
{
    protected ScanStepStateBase(THost host)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>工位宿主。</summary>
    protected THost Host { get; }

    /// <inheritdoc />
    public abstract string Name { get; }

    /// <inheritdoc />
    public virtual Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        Host.SetError(null);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public virtual Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public virtual async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        DateTime deadline = Host.ScanTimeoutMs > 0
            ? DateTime.UtcNow.AddMilliseconds(Host.ScanTimeoutMs)
            : DateTime.MaxValue;

        while (!cancellationToken.IsCancellationRequested)
        {
            string? pending = Host.TakePendingBarcode();
            if (pending is not null)
            {
                string barcode = ScanCodeValidationService.CleanBarcode(pending);
                if (ScanCodeValidationService.IsUsableBarcode(barcode))
                {
                    // ① 本地码规则
                    if (Host.ValidateProfileRule(barcode) is { } localRejection)
                    {
                        await RejectAsync(localRejection, ScanRejectKind.LocalRule, cancellationToken).ConfigureAwait(false);
                        return;
                    }

                    // ② 重测限制闸口（本地通过后、在线校验前）
                    if (Host.RetestLimitGate is { } retestLimitGate)
                    {
                        RetestLimitDecision decision = await retestLimitGate
                            .EvaluateAsync(barcode, Host.ModuleId ?? string.Empty, cancellationToken)
                            .ConfigureAwait(false);
                        if (!decision.IsAllowed)
                        {
                            await RejectAsync(
                                decision.Message ?? "已达重测限制",
                                ScanRejectKind.RetestLimit,
                                cancellationToken).ConfigureAwait(false);
                            return;
                        }
                    }

                    // ③ 在线校验（超时/不可达一律按在线失败处理）
                    if (Host.ExternalValidation is { } externalValidation)
                    {
                        string? onlineRejection = await externalValidation.ValidateAsync(
                            barcode,
                            Host.StationNumber,
                            Host.StationName,
                            Host.ModuleId ?? string.Empty,
                            cancellationToken).ConfigureAwait(false);
                        if (onlineRejection is not null)
                        {
                            await RejectAsync(onlineRejection, ScanRejectKind.OnlineValidation, cancellationToken).ConfigureAwait(false);
                            return;
                        }
                    }

                    ScanStepOutcome outcome = await Host.OnScanVerifiedAsync(barcode, cancellationToken).ConfigureAwait(false);
                    if (outcome is ScanStepOutcome.Completed or ScanStepOutcome.Aborted)
                    {
                        return;
                    }

                    // Retry：闸门期间出现新码等场景，回到主循环重新校验。
                    continue;
                }
            }

            if (DateTime.UtcNow > deadline)
            {
                await Host.OnScanRejectedAsync(Host.FormatScanTimeoutMessage(), kind: null, isTimeout: true, cancellationToken).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Host.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>校验拒绝：统一记一条带失败类型的日志，再交给宿主执行回退动作。</summary>
    private async Task RejectAsync(string reason, ScanRejectKind kind, CancellationToken cancellationToken)
    {
        AppLogger.Warn(
            $"[{Host.StationName}] 扫码校验未通过（{kind}）：{reason}",
            "ScanStep",
            category: LogCategory.Test);
        await Host.OnScanRejectedAsync(reason, kind, isTimeout: false, cancellationToken).ConfigureAwait(false);
    }
}
