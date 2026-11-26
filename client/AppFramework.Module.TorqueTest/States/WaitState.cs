// ============================================================================
//  文件：WaitState.cs
//  说明：等待启动状态（初始状态/待机）。对齐旧程序状态语义：旧程序 Stop 为待机
//        状态、Wait 未实现功能，新程序由本状态承载待机职责：
//        进入时清理上轮错误信息与残留条码；驻留行为为空（事件循环空闲等待），
//        待机触发通道有两条：
//        - 扫码枪/UI 手动输入：外部投递 Start 事件（Wait → SequenceCheck，
//          仅发起序列号校验；进清零检查仍须 PLC 发 11）
//        - PLC 采集标志：编排器后台待机轮询读取 11/1 并投递 Start/PlcGoStarted
//          事件（对应旧 StateStop 的待机轮询，11→开始流程、1→直接去程）
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.TorqueTest.States;

/// <summary>
/// 等待启动状态（初始状态/待机）。进入时清理上轮错误信息并丢弃残留条码；
/// 驻留行为为空——待机期间无需周期性自处理，触发统一由事件投递即时处理
/// （扫码/手动输入与编排器待机轮询均投递事件；引擎已支持驻留期事件打断）：
/// PLC 采集标志 11→Start、1→<see cref="TorqueTestEvents.PlcGoStarted"/>，
/// 承载旧程序 StateStop 的待机职责。保留空驻留可避免待机期无意义轮询占用状态机线程。
/// 注：扫码/手动输入起的 Start 只把流程推到 SequenceCheck，
/// 清零检查（StartZeroCheck）恒由 PLC 的 11 采集标志驱动进入。
/// </summary>
public sealed class WaitState : TorqueTestStateBase
{
    /// <param name="context">工位上下文</param>
    public WaitState(TorqueTestContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => TorqueTestStates.Wait;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 就绪：停止收集（原已停止态职责，StopCollection 幂等，无论从 Run*/Stop 路径回到待机都确保落盘）、
        // 清空上轮错误信息，保留结果供外部读取；
        // 丢弃测试期间挂起的残留条码（对应旧程序"运行中无法设置二维码"语义）
        Context.StopCollection();
        Context.ErrorMessage = null;
        Context.TakePendingBarcode();
        // 清抢占待领取/领取来源标志（回待机即作废本轮广播，避免残留误判下一轮）
        Context.ResetPreemptiveFlags();
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 无驻留行为：待机期无需自处理，事件由引擎即时消费（驻留期事件可打断）；
        // 保留空实现避免待机轮询占用状态机线程
        return Task.CompletedTask;
    }
}
