// ============================================================================
//  文件：WaitState.cs
//  说明：等待启动状态（初始状态/待机）。进入时清理上轮错误/挂起条码/抢占标记；
//        档案下发标记复位（下一轮重新下发并回读）；结果保留供主页/保存读取。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.ServoPress.States;

public sealed class WaitState : ServoPressStateBase
{
    public WaitState(Runtime.ServoPressContext context) : base(context)
    {
    }

    public override string Name => ServoPressStates.Wait;

    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        Context.ErrorMessage = null;
        Context.TakePendingBarcode();
        Context.ResetPreemptiveFlags();
        Context.DownloadProgress = null;
        Context.ProfileDownloaded = false;
        Context.AbortReason = null;
        Context.TriggerStatusText = string.Empty;
        return Task.CompletedTask;
    }

    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
