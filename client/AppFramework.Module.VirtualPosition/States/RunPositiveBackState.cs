// ============================================================================
//  文件：RunPositiveBackState.cs
//  说明：二次去程测试状态（三段流程的第三段）。回程结束后 PLC 再次正向运行，
//        本状态切换为 Go2 收集并轮询 PLC 采集标志：0→停止请求、4→二次去程完成
//        （进入完成态处理）；同去程/回程做传感器超量程保护与超时/连读失败保护。
//        映射旧虚位程序 StateRunStatePositiveBack（其 CollectFlag==4 → Completed）。
//        虚位测量正是比较 Go 与 Go2 两路同向接近曲线在等载荷下的角度间隙，
//        故本段是虚位（相对扭力）多出的第三段原始数据。
//  取舍：旧程序 StateRunStatePositiveBack.Exit 内有一段 Process_End 收尾补采
//        （起点角度连续再现即停）。该补采集时敏感、依赖真机线程节奏，此处保守
//        退化为仅依赖 PLC 采集标志==4 判定完成，落盘前由 CompletedState 统一 StopCollection。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.VirtualPosition.States;

/// <summary>
/// 二次去程测试状态。进入时清空 Go2 缓冲并切换收集目标为 Go2 曲线；
/// 驻留行为为轮询 PLC 采集标志（CollectFlag）：
/// <list type="bullet">
/// <item>0 → 触发 <see cref="VirtualPositionEvents.StopRequested"/></item>
/// <item>4 → 触发 <see cref="VirtualPositionEvents.PositiveBackCompleted"/>（二次去程完成，进入完成态）</item>
/// <item>传感器超量程/超时/连续读取失败 → 触发 <see cref="VirtualPositionEvents.EmergencyStopRequested"/></item>
/// </list>
/// </summary>
public sealed class RunPositiveBackState : VirtualPositionStateBase
{
    /// <param name="context">工位上下文</param>
    public RunPositiveBackState(VirtualPositionContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => VirtualPositionStates.RunPositiveBack;

    /// <inheritdoc />
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 清空 Go2 缓冲并切换收集目标为 Go2（订阅保持，数据回调按阶段分流）
        Context.StartGo2Collection();

        // 通知 PLC 二次去程测试进行中（旧程序 StateRunStatePositiveBack.Enter：TestEndFlag=1）
        // 离线降级：同去程/回程，仅防等锁期间链路断开；驻留轮询仍按既有语义判失败保护
        try
        {
            await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.TestEndFlagAddr, 1, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PlcNotConnectedException)
        {
            AppLogger.Warn($"[{Context.StationName}] PLC 离线，TestEndFlag=1 写入降级忽略（二次去程进入）", "VirtualPosition", category: LogCategory.Test);
        }
    }

    /// <inheritdoc />
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(Context.RunTimeoutMs);
        int consecutiveFailures = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            // 传感器超量程保护
            if (Context.EmergencyRequested)
            {
                await Context.FireEventAsync(VirtualPositionEvents.EmergencyStopRequested).ConfigureAwait(false);
                return;
            }

            // 轮询 PLC 采集标志
            ushort collectFlag;
            try
            {
                collectFlag = await Context.PlcClient
                    .ReadAsync<ushort>(Context.Addresses.CollectFlagAddr, cancellationToken)
                    .ConfigureAwait(false);
                consecutiveFailures = 0;
            }
            catch (InvalidOperationException)
            {
                if (++consecutiveFailures >= Context.MaxConsecutiveReadFailures)
                {
                    Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_ReturnPLCReadFail"], Context.StationNumber, consecutiveFailures);
                    await Context.FireEventAsync(VirtualPositionEvents.EmergencyStopRequested).ConfigureAwait(false);
                    return;
                }
                await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // 0=PLC 请求停止
            if (collectFlag == 0)
            {
                await Context.FireEventAsync(VirtualPositionEvents.StopRequested).ConfigureAwait(false);
                return;
            }

            // 4=二次去程完成（对应旧程序 StateRunStatePositiveBack：CollectFlag==4 → Completed）
            if (collectFlag == 4)
            {
                await Context.FireEventAsync(VirtualPositionEvents.PositiveBackCompleted).ConfigureAwait(false);
                return;
            }

            // 超时保护
            if (DateTime.UtcNow > deadline)
            {
                Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_ReturnTimeout"], Context.StationNumber, Context.RunTimeoutMs);
                await Context.FireEventAsync(VirtualPositionEvents.EmergencyStopRequested).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }
}
