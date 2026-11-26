// ============================================================================
//  文件：RunningState.cs
//  说明：测试运行状态。驻留期间以双档轮询采集 PLC 实时数据（采样器负责逐步切片
//        与曲线原始点缓冲），直到出现完成/终止条件：
//        完成：动作完成信号(P5-100/1380) 置位 / OK(1381) 或 NG(1382) 置位 /
//              伺服状态 = 20（任务完成等待下一步）；
//        终止：故障码(5380) 非 0 / 伺服状态 ∈ {30 产品NG,31 暂停,32 急停,
//              33 光幕,40 伺服故障} / 超出档案总超时（OverallTimeoutSeconds）；
//        PLC 通讯中断：回待机并提示（不产出产品结果）。
//        终止（含异常）一律经 RunCompleted 进 Completed：结果按 NG 记录且曲线保留，
//        错误信息同时上抛弹窗——避免现场故障时数据与曲线被丢弃。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.States;

/// <summary>
/// 测试运行状态：采样循环 + 完成/终止判定。
/// </summary>
public sealed class RunningState : ServoPressStateBase
{
    /// <summary>连续读失败上限（达到即判定通讯中断回待机；RTU 偶发超时不应误判）</summary>
    private const int MaxConsecutiveReadFailures = 5;

    /// <param name="context">工位上下文</param>
    public RunningState(ServoPressContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => ServoPressStates.Running;

    /// <inheritdoc />
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        ServoPressStationSection station = Context.StationSection;
        int timeoutSeconds = Context.RunSettings?.OverallTimeoutSeconds ?? 300;
        DateTime deadline = DateTime.UtcNow.AddSeconds(Math.Max(1, timeoutSeconds));
        int consecutiveFailures = 0;
        bool reachedCompleted = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            IServoPressTransport? plc = Context.Transport;
            if (plc is null || !plc.IsConnected)
            {
                Context.ErrorMessage = LanguageManager.Instance["SP_Err_PlcLost"];
                Context.EndRun();
                await Context.FireEventAsync(ServoPressEvents.PlcLost).ConfigureAwait(false);
                return;
            }

            ServoPressSnapshot snapshot;
            try
            {
                snapshot = await Context.Sampler.PollFastAsync(plc, cancellationToken).ConfigureAwait(false);
                if (Context.Sampler.ShouldPollSlow(station.SlowPollIntervalMs))
                {
                    snapshot = await Context.Sampler.PollSlowAsync(plc, cancellationToken).ConfigureAwait(false);
                }

                consecutiveFailures = 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (PlcNotConnectedException)
            {
                Context.ErrorMessage = LanguageManager.Instance["SP_Err_PlcLost"];
                Context.EndRun();
                await Context.FireEventAsync(ServoPressEvents.PlcLost).ConfigureAwait(false);
                return;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                AppLogger.Warn(
                    $"[{Context.StationName}] 运行采样失败（{consecutiveFailures}/{MaxConsecutiveReadFailures}）：{ex.Message}",
                    "ServoPress", category: LogCategory.Test);

                if (consecutiveFailures >= MaxConsecutiveReadFailures)
                {
                    Context.ErrorMessage = LanguageManager.Instance["SP_Err_PlcLost"];
                    Context.EndRun();
                    await Context.FireEventAsync(ServoPressEvents.PlcLost).ConfigureAwait(false);
                    return;
                }

                await Task.Delay(Math.Max(50, station.PollIntervalMs), cancellationToken).ConfigureAwait(false);
                continue;
            }

            // 1) 故障码优先（PLC 侧判定出具体原因）
            if (snapshot.FaultCode != 0)
            {
                // 故障文案走统一入口（与主页/调试页同一套中文，含“未知故障码 N”兜底）
                Context.ErrorMessage = string.Format(
                    LanguageManager.Instance["SP_Err_PlcFault"],
                    ServoPressEnumText.ToFaultDisplayText(snapshot.FaultCode));
                reachedCompleted = true;
                break;
            }

            // 2) 伺服状态异常终止（含产品 NG）
            if (IsAbnormalState(snapshot.State))
            {
                int stateValue = snapshot.State;
                // 产品 NG 属正常终止（结果已判定），只记日志；其余为故障，需提示
                if (stateValue == (int)ServoDriverState.ProductNg)
                {
                    AppLogger.Info(
                        $"[{Context.StationName}] PLC 判定产品 NG（伺服状态 {stateValue}）",
                        "ServoPress", category: LogCategory.Test);
                }
                else
                {
                    Context.ErrorMessage = string.Format(
                        LanguageManager.Instance["SP_Err_PlcState"],
                        stateValue,
                        ((ServoDriverState)stateValue).ToDisplayText());
                }

                reachedCompleted = true;
                break;
            }

            // 3) 完成信号：动作完成 / OK / NG / 任务完成等待下一步
            if (IsRunCompleted(snapshot, station))
            {
                reachedCompleted = true;
                break;
            }

            // 4) 总超时兜底
            if (DateTime.UtcNow > deadline)
            {
                Context.ErrorMessage = string.Format(LanguageManager.Instance["SP_Err_Timeout"], timeoutSeconds);
                reachedCompleted = true;
                break;
            }

            await Task.Delay(Math.Max(20, station.PollIntervalMs), cancellationToken).ConfigureAwait(false);
        }

        // 取消（停用/退出）时不产出结果，避免把中断记成 NG
        if (!reachedCompleted)
        {
            Context.EndRun();
            return;
        }

        Context.EndRun();
        Context.TestFinishedAt = DateTime.Now;
        await Context.FireEventAsync(ServoPressEvents.RunCompleted).ConfigureAwait(false);
    }

    /// <summary>是否为异常终止的伺服状态（产品 NG / 暂停 / 急停 / 光幕 / 伺服故障）</summary>
    private static bool IsAbnormalState(int state) =>
        state is (int)ServoDriverState.ProductNg
            or (int)ServoDriverState.Pause
            or (int)ServoDriverState.EmergencyStop
            or (int)ServoDriverState.LightCurtainTrigger
            or (int)ServoDriverState.ServoError;

    /// <summary>
    /// 是否达到运行完成条件：动作完成信号（可关）/ OK 或 NG 信号（可关）/
    /// 伺服状态 = 20（任务完成等待下一步，PLC 侧默认完成态）。
    /// </summary>
    private static bool IsRunCompleted(ServoPressSnapshot snapshot, ServoPressStationSection station)
    {
        if (station.ActionCompleteSignalEnabled && snapshot.ActionCompleteSignal != 0)
        {
            return true;
        }

        if (station.OkNgSignalEnabled && (snapshot.OkSignal != 0 || snapshot.NgSignal != 0))
        {
            return true;
        }

        return snapshot.State == (int)ServoDriverState.WaitForNextStep;
    }
}
