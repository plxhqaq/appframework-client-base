// ============================================================================
//  文件：RunNegativeState.cs
//  说明：回程测试状态。切换为回程收集，轮询 PLC 采集标志：
//        0→停止请求、4→回程完成；同去程做传感器/扭矩保护。
//        映射旧 StateRunStateNegative。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.TorqueTest.States;

/// <summary>
/// 回程测试状态。进入时清空回程缓冲并切换收集目标为 Back 曲线；
/// 驻留行为为轮询 PLC 采集标志（CollectFlag）：
/// <list type="bullet">
/// <item>0 → 触发 <see cref="TorqueTestEvents.StopRequested"/></item>
/// <item>4 → 触发 <see cref="TorqueTestEvents.BackCompleted"/>（测试完成）</item>
/// <item>传感器超量程/超时/连续读取失败 → 触发 <see cref="TorqueTestEvents.EmergencyStopRequested"/></item>
/// </list>
/// </summary>
public sealed class RunNegativeState : TorqueTestStateBase
{
    /// <param name="context">工位上下文</param>
    public RunNegativeState(TorqueTestContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => TorqueTestStates.RunNegative;

    /// <inheritdoc />
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 清空回程缓冲并切换收集目标为 Back（订阅保持，数据回调按阶段分流）
        Context.StartBackCollection();

        // 通知 PLC 回程测试进行中（旧程序 StateRunStateNegative.Enter：TestEndFlag=1）
        // 离线降级：同去程，仅防等锁期间链路断开；驻留轮询仍按既有语义判失败保护
        try
        {
            await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.TestEndFlagAddr, 1, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PlcNotConnectedException)
        {
            AppLogger.Warn($"[{Context.StationName}] PLC 离线，TestEndFlag=1 写入降级忽略（回程进入）", "TorqueTest", category: LogCategory.Test);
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
                await Context.FireEventAsync(TorqueTestEvents.EmergencyStopRequested).ConfigureAwait(false);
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
                    await Context.FireEventAsync(TorqueTestEvents.EmergencyStopRequested).ConfigureAwait(false);
                    return;
                }
                await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // 0=PLC 请求停止
            if (collectFlag == 0)
            {
                await Context.FireEventAsync(TorqueTestEvents.StopRequested).ConfigureAwait(false);
                return;
            }

            // 4=测试完成（对应旧程序 CollectFlag==4）
            if (collectFlag == 4)
            {
                await Context.FireEventAsync(TorqueTestEvents.BackCompleted).ConfigureAwait(false);
                return;
            }

            // 超时保护
            if (DateTime.UtcNow > deadline)
            {
                Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_ReturnTimeout"], Context.StationNumber, Context.RunTimeoutMs);
                await Context.FireEventAsync(TorqueTestEvents.EmergencyStopRequested).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }
}
