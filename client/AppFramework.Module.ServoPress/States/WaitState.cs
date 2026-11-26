// ============================================================================
//  文件：WaitState.cs
//  说明：等待启动状态（初始状态/待机）。进入时清理上轮残留（错误信息/挂起条码/
//        抢占标记/曲线缓冲）；驻留行为为空（事件驱动）。
//        触发通道：扫码枪/UI 经 SubmitSerialNumberAsync 投递 Start 事件
//        （Wait → ScanCheck，仅发起条码校验）。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.ServoPress.States;

/// <summary>
/// 等待启动状态（初始状态/待机）。进入时清理上轮错误与残留条码；
/// 驻留期间无周期性自处理（引擎支持驻留期事件即时打断）。
/// </summary>
public sealed class WaitState : ServoPressStateBase
{
    /// <param name="context">工位上下文</param>
    public WaitState(Runtime.ServoPressContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => ServoPressStates.Wait;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 就绪：清空上轮错误（结果保留供外部读取）、丢弃残留条码、清抢占标记；
        // 曲线缓冲在新一轮 Download 成功后统一重置（此处不动，避免主页上一轮曲线瞬间清空）
        Context.ErrorMessage = null;
        Context.TakePendingBarcode();
        Context.ResetPreemptiveFlags();
        Context.DownloadProgress = null;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 无驻留行为：待机期无需自处理，事件由引擎即时消费（驻留期事件可打断）
        return Task.CompletedTask;
    }
}
