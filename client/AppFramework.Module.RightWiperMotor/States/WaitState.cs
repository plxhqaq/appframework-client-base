using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.RightWiperMotor.States;

public sealed class WaitState : RightWiperStateBase
{
    public WaitState(RightWiperContext context) : base(context)
    {
    }

    public override string Name => RightWiperStates.Wait;

    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        Context.ResetForWait();
        return Task.CompletedTask;
    }

    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
