// ============================================================================
//  文件：EmergencyStopState.cs
//  说明：急停状态。传感器超量程/超时/PLC 通讯失败等异常进入，
//        停止收集并记录错误信息，等待人工复位。映射旧虚位程序 StateEmergencyStop。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.Module.VirtualPosition.States;

/// <summary>
/// 急停状态。进入时停止数据收集、保留错误信息并向 PLC 写 CollectFlag=5；
/// 驻留轮询 CollectFlag（旧程序 StateEmergencyStop）：非 0 即认为 PLC 已复位，自动回待机。
/// </summary>
public sealed class EmergencyStopState : VirtualPositionStateBase
{
    /// <param name="context">工位上下文</param>
    public EmergencyStopState(VirtualPositionContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => VirtualPositionStates.EmergencyStop;

    /// <inheritdoc />
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        Context.StopCollection();
        Context.ErrorMessage ??= string.Format(LanguageManager.Instance["LOG_EmergencyStop"], Context.StationNumber);

        // 通知 PLC 异常状态（旧程序 StateEmergencyStop.Enter：CollectFlag=5）。
        // 急停常伴随通信异常，写失败降级忽略（不阻断人工复位路径）
        try
        {
            await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.CollectFlagAddr, 5, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // PLC 离线降级
        }
    }

    /// <summary>
    /// 轮询 PLC 采集标志：非 0 则回待机（对齐旧程序 StateEmergencyStop.Execute：
    /// <c>CollectFlagValue != 0 → Stop</c>）。PLC 离线时保持急停继续等，不退出。
    /// </summary>
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                ushort flag = await Context.PlcClient
                    .ReadAsync<ushort>(Context.Addresses.CollectFlagAddr, cancellationToken)
                    .ConfigureAwait(false);
                if (flag != 0)
                {
                    await Context.FireEventAsync(VirtualPositionEvents.StopRequested).ConfigureAwait(false);
                    return;
                }
            }
            catch (InvalidOperationException)
            {
                // PLC 离线（PlcNotConnectedException 派生自 InvalidOperationException）：保持急停继续等
            }

            await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }
}
