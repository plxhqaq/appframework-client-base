using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;

namespace AppFramework.Module.RightWiperMotor.States;

public sealed class RunningState : RightWiperStateBase
{
    public RunningState(RightWiperContext context) : base(context)
    {
    }

    public override string Name => RightWiperStates.Running;

    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        Context.BeginTest();
        return Task.CompletedTask;
    }

    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(Context.SerialNumber))
        {
            Context.ErrorMessage = "未提供序列号，测试中止";
            await Context.FireEventAsync(RightWiperEvents.Completed, cancellationToken).ConfigureAwait(false);
            return;
        }

        RightWiperTestEngine engine = Context.CreateEngine();
        RightWiperTestSnapshot snapshot = await engine.RunAsync(Context.SerialNumber, cancellationToken).ConfigureAwait(false);
        Context.CompleteTest(snapshot);

        if (Context.ResultCompletedHandler is { } handler)
        {
            _ = ReportCompletionAsync(handler, snapshot);
        }

        await Context.FireEventAsync(
            RightWiperEvents.Completed,
            cancellationToken.IsCancellationRequested ? CancellationToken.None : cancellationToken).ConfigureAwait(false);
    }

    private static async Task ReportCompletionAsync(Func<RightWiperTestSnapshot, Task> handler, RightWiperTestSnapshot snapshot)
    {
        try
        {
            await handler(snapshot).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppLogger.Error($"工位 {snapshot.StationName} 结果保存上传失败：{ex.Message}", ex, "RightWiperMotor", category: LogCategory.Data);
        }
    }
}
