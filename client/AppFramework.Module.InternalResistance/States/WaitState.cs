using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.InternalResistance.States;

/// <summary>
/// 等待启动状态（初始状态/待机）。驻留行为为空：待机期的入队与触发由
/// <see cref="InternalResistanceContext.PollIdleAsync"/>（PLC 握手）与手动启动投递，
/// 本状态只负责进入时就绪清理（错误信息、未启动的残留队列/条码）。
/// </summary>
public sealed class WaitState(InternalResistanceContext context) : InternalResistanceStateBase(context)
{
    /// <inheritdoc />
    public override string Name => InternalResistanceStates.Wait;

    /// <inheritdoc />
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        await Context.ReconcilePlcAcknowledgementsAsync().ConfigureAwait(false);
        // 就绪：清上轮错误；入队后未启动即复位的残留在回待机时一律作废，
        // 避免下一轮 Start 把上一轮的旧条码当成本轮待测子站
        Context.ErrorMessage = null;
        Context.ClearPendingRuns();
    }

    /// <inheritdoc />
    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
