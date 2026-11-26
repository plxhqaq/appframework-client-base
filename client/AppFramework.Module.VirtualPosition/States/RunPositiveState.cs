// ============================================================================
//  文件：RunPositiveState.cs
//  说明：去程测试状态。清空并开启去程收集、写测试结束标志，轮询 PLC 采集标志：
//        0→停止请求、2→去程完成；期间由数据回调持续收集并做传感器/力值上限保护。
//        映射旧虚位程序 StateRunStatePositive。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.VirtualPosition.States;

/// <summary>
/// 去程测试状态。进入时清空曲线缓冲并开启去程收集、置位测试结束标志；
/// 驻留行为为轮询 PLC 采集标志（CollectFlag）：
/// <list type="bullet">
/// <item>0 → 触发 <see cref="VirtualPositionEvents.StopRequested"/>（PLC 请求停止）</item>
/// <item>2 → 触发 <see cref="VirtualPositionEvents.GoCompleted"/>（去程完成，进入回程）</item>
/// <item>传感器超量程 → 触发 <see cref="VirtualPositionEvents.EmergencyStopRequested"/></item>
/// <item>力值达上限 → 写 PLC 提前回程标志（TestRunNegFlag=1，通知 PLC 提前反向）</item>
/// <item>超时/连续读取失败 → 触发 <see cref="VirtualPositionEvents.EmergencyStopRequested"/></item>
/// </list>
/// 轮询带超时上限与取消令牌检查，避免无限阻塞状态机事件循环。
/// </summary>
public sealed class RunPositiveState : VirtualPositionStateBase
{
    /// <param name="context">工位上下文</param>
    public RunPositiveState(VirtualPositionContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => VirtualPositionStates.RunPositive;

    /// <inheritdoc />
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 清空 Go/Back 缓冲并重置分组与保护状态，开启去程收集
        Context.StartGoCollection();

        // 通知 PLC 测试进行中（旧程序：TestEndFlag=1）
        // 离线降级：进入本状态前必然刚成功读到采集标志，此处仅防极小概率的
        // 等锁期间链路断开；写失败不阻断转换，驻留轮询仍按既有语义判失败保护
        try
        {
            await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.TestEndFlagAddr, 1, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PlcNotConnectedException)
        {
            AppLogger.Warn($"[{Context.StationName}] PLC 离线，TestEndFlag=1 写入降级忽略（去程进入）", "VirtualPosition", category: LogCategory.Test);
        }
    }

    /// <inheritdoc />
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(Context.RunTimeoutMs);
        int consecutiveFailures = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            // 传感器超量程保护（数据回调检测并置位）
            if (Context.EmergencyRequested)
            {
                await Context.FireEventAsync(VirtualPositionEvents.EmergencyStopRequested).ConfigureAwait(false);
                return;
            }

            // 力值达上限：通知 PLC 提前进入回程（只写一次）
            if (Context.EarlyReturnRequested && Context.TryMarkEarlyReturnNotified())
            {
                await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.TestRunNegFlagAddr, 1, cancellationToken)
                    .ConfigureAwait(false);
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
                // PLC 读取失败（断线重连仍失败）：计数后重试，达到上限转急停
                if (++consecutiveFailures >= Context.MaxConsecutiveReadFailures)
                {
                    Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_GoPLCReadFail"], Context.StationNumber, consecutiveFailures);
                    await Context.FireEventAsync(VirtualPositionEvents.EmergencyStopRequested).ConfigureAwait(false);
                    return;
                }
                await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // 0=PLC 请求停止（对应旧程序 CollectFlag==0 → Stop）
            if (collectFlag == 0)
            {
                await Context.FireEventAsync(VirtualPositionEvents.StopRequested).ConfigureAwait(false);
                return;
            }

            // 2=去程完成（对应旧程序 CollectFlag==2 → RunStateNegative）
            if (collectFlag == 2)
            {
                await Context.FireEventAsync(VirtualPositionEvents.GoCompleted).ConfigureAwait(false);
                return;
            }

            // 超时保护
            if (DateTime.UtcNow > deadline)
            {
                Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_GoTimeout"], Context.StationNumber, Context.RunTimeoutMs);
                await Context.FireEventAsync(VirtualPositionEvents.EmergencyStopRequested).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }
}
