// ============================================================================
//  文件：ScanStepStateBase.cs
//  说明：扫码工步共享状态基类。统一负责条码清洗、空码/NoRead 过滤、档案规则、
//        外部准入校验（ModuleId 自动注入、fail-closed）、超时文案与轮询节拍；
//        模块只实现 IScanStepHost 的钩子（成功动作/失败动作），特殊时序不受约束。
//        与 S1 的 ScanCodeValidationService 等价语义：空规则放行、非法正则拒绝、
//        未接集成层放行。
// ============================================================================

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
                    string? rejection = Host.ValidateProfileRule(barcode)
                        ?? (Host.ExternalValidation is { } externalValidation
                            ? await externalValidation.ValidateAsync(
                                barcode,
                                Host.StationNumber,
                                Host.StationName,
                                Host.ModuleId ?? string.Empty,
                                cancellationToken).ConfigureAwait(false)
                            : null);

                    if (rejection is not null)
                    {
                        await Host.OnScanRejectedAsync(rejection, isTimeout: false, cancellationToken).ConfigureAwait(false);
                        return;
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
                await Host.OnScanRejectedAsync(Host.FormatScanTimeoutMessage(), isTimeout: true, cancellationToken).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Host.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }
}
