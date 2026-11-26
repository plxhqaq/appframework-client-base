// ============================================================================
//  文件：WaitState.cs
//  说明：等待启动状态（初始状态/待机）。进入时清理上轮错误信息并丢弃残留条码；
//        驻留行为为空（事件驱动）——现场无 PLC，待机期无轮询源，
//        触发通道为：扫码枪/UI 手动输入经 SubmitSerialNumberAsync 投递 Start 事件
//        （Wait → ScanCheck，仅发起条码校验；校验通过即自动进测试，无 PLC 闸门）。
//        测试结果在回到待机后保留（供外部读取），仅下一轮测试开启时刷新。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.HipotTest.States;

/// <summary>
/// 等待启动状态（初始状态/待机）。进入时清理上轮错误信息并丢弃残留条码；
/// 驻留行为为空——待机期间无需周期性自处理，触发统一由事件投递即时处理
/// （引擎已支持驻留期事件打断）。
/// </summary>
public sealed class WaitState : HipotTestStateBase
{
    /// <param name="context">工位上下文</param>
    public WaitState(HipotTestContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => HipotTestStates.Wait;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 就绪：清空上轮错误信息（结果保留供外部读取）、丢弃测试期间挂起的残留条码、
        // 清抢占待领取标记（回待机即作废本轮广播，避免残留误判下一轮）
        Context.ErrorMessage = null;
        Context.TakePendingBarcode();
        Context.ResetPreemptiveFlags();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 无驻留行为：待机期无需自处理，事件由引擎即时消费（驻留期事件可打断）
        return Task.CompletedTask;
    }
}
