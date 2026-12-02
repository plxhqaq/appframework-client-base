using AppFramework.Core.Internationalization;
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
            Context.ErrorMessage = LanguageManager.Instance["RW_Error_NoSerial"];
            await Context.FireEventAsync(RightWiperEvents.Completed, cancellationToken).ConfigureAwait(false);
            return;
        }

        RightWiperTestSnapshot snapshot = await Context.RunTestAsync(Context.SerialNumber, cancellationToken).ConfigureAwait(false);
        Context.CompleteTest(snapshot);

        // 报警中止按老程序复位流程收尾：不落库、不上传，仅复位回待机，避免产生一条虚假 NG。
        if (Context.ResultCompletedHandler is { } handler && !snapshot.AlarmAborted)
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
            AppLogger.Error(
                string.Format(LanguageManager.Instance["RW_Log_SaveUploadFailed"], snapshot.StationName, ex.Message),
                ex,
                "RightWiperMotor",
                category: LogCategory.Data);
        }
    }
}
