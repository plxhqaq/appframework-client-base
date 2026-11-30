using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.RightWiperMotor.States;

public abstract class RightWiperStateBase : IState
{
    protected RightWiperStateBase(RightWiperContext context)
    {
        Context = context ?? throw new ArgumentNullException(nameof(context));
    }

    protected RightWiperContext Context { get; }

    public abstract string Name { get; }

    public virtual Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public virtual Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public abstract Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default);
}
