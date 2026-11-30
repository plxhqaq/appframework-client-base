using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.RightWiperMotor.States;

public sealed class CompletedState : RightWiperStateBase
{
    public CompletedState(RightWiperContext context) : base(context)
    {
    }

    public override string Name => RightWiperStates.Completed;

    public override Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        => Context.FireEventAsync(RightWiperEvents.Reset, cancellationToken);
}
