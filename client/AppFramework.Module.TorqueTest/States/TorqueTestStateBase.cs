// ============================================================================
//  文件：TorqueTestStateBase.cs
//  说明：扭力测试状态基类。共享工位上下文，默认空实现进入/退出钩子。
// ============================================================================

using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.TorqueTest.States;

/// <summary>
/// 扭力测试状态基类。子类通过 <see cref="Context"/> 访问工位数据、
/// PLC 客户端与事件触发。
/// </summary>
public abstract class TorqueTestStateBase : IState
{
    /// <summary>工位上下文（与同工位各状态共享）</summary>
    protected readonly TorqueTestContext Context;

    /// <param name="context">工位上下文</param>
    protected TorqueTestStateBase(TorqueTestContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <inheritdoc />
    public abstract string Name { get; }

    /// <inheritdoc />
    public virtual Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public virtual Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public abstract Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default);
}
