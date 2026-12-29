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

        RightWiperTestSnapshot snapshot;
        try
        {
            snapshot = await Context.RunTestAsync(Context.SerialNumber, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 工位停止/释放导致的取消：按正常取消收尾，由状态机统一退出。
            throw;
        }
        catch (Exception ex)
        {
            // 进入测试体前的异常（主板被调试命令占用、未绑定档案等）若直接冒泡，状态机会停在
            // Running 且没有复位出口，现场表现只能重启。折算成一条失败结果走
            // Running→Completed→Wait 正常收尾，急停/复位即可恢复。
            AppLogger.Error(
                string.Format(LanguageManager.Instance["RW_Log_TestEntryFailed"], Context.StationName, ex.Message),
                ex,
                "RightWiperMotor",
                category: LogCategory.Device);
            snapshot = Context.RecordTestEntryFailure(ex.Message);
            // 尚未进入测试引擎（档案缺失/主板被占用等）时引擎不会写 Start=2/0：
            // 由上位机在这里把 PLC 启动信号清回 0，避免残留 Start=1 让下一次扫码无需按钮直接再校验。
            await Context.ResetStartSignalAsync().ConfigureAwait(false);
        }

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
