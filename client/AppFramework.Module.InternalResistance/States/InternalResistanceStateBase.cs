using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.InternalResistance.States;

/// <summary>内腔电阻状态基类：共享工位上下文，默认空实现进入/退出钩子。</summary>
public abstract class InternalResistanceStateBase : IState
{
    /// <summary>工位上下文（与同工位各状态共享）</summary>
    protected readonly InternalResistanceContext Context;

    /// <param name="context">工位上下文</param>
    protected InternalResistanceStateBase(InternalResistanceContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    /// <inheritdoc />
    public abstract string Name { get; }

    /// <inheritdoc />
    public virtual Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public virtual Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <inheritdoc />
    public abstract Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default);
}
