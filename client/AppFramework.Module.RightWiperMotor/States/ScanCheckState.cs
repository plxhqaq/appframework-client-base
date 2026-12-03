using AppFramework.Core.Internationalization;
using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.RightWiperMotor.States;

/// <summary>
/// 等待扫码状态：PLC 启动信号已到、本地无码且开启自动扫码时进入。
/// 驻留轮询挂起条码（扫码枪投递/手动输入）——取到码即绑定序列号并开始测试；
/// 达到扫码超时（<see cref="RightWiperContext.ScanTimeoutMs"/>，0 = 不限时）则清码回退待机。
/// 扫码枪的周期触发与超时对时由扫码路由负责，本状态只兜底校验与回退。
/// </summary>
public sealed class ScanCheckState : RightWiperStateBase
{
    private const int PollDelayMs = 50;

    public ScanCheckState(RightWiperContext context) : base(context)
    {
    }

    public override string Name => RightWiperStates.ScanCheck;

    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        Context.ErrorMessage = null;
        return Task.CompletedTask;
    }

    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        DateTime deadline = Context.ScanTimeoutMs > 0
            ? DateTime.UtcNow.AddMilliseconds(Context.ScanTimeoutMs)
            : DateTime.MaxValue;

        while (!cancellationToken.IsCancellationRequested)
        {
            string? barcode = Context.TakePendingBarcode();
            if (barcode is not null)
            {
                barcode = barcode.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
                if (barcode.Length > 0 && !barcode.Equals("NoRead", StringComparison.OrdinalIgnoreCase))
                {
                    string? rejection = await Context.ValidateScannedSerialAsync(barcode, cancellationToken).ConfigureAwait(false);
                    if (rejection is not null)
                    {
                        await Context.FireEventAsync(RightWiperEvents.Reset, cancellationToken).ConfigureAwait(false);
                        // ResetForWait 会清空错误信息；提示放在回待机之后，确保操作员能看到校验失败原因。
                        Context.ErrorMessage = rejection;
                        return;
                    }

                    Context.BindSerialNumber(barcode);
                    await Context.FireEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
                    return;
                }
            }

            if (DateTime.UtcNow > deadline)
            {
                Context.ReportProgress(LanguageManager.Instance["RW_Log_ScanTimeout"]);
                await Context.FireEventAsync(RightWiperEvents.Reset, cancellationToken).ConfigureAwait(false);
                return;
            }

            await Task.Delay(PollDelayMs, cancellationToken).ConfigureAwait(false);
        }
    }
}
