// ============================================================================
//  文件：StartZeroCheckState.cs
//  说明：启动前清零检查状态。对齐旧 StateStartZeroCheck 语义：
//        入口前提：只能由 PLC 发送 11 采集标志驱动进入（闸门见
//        SequenceCheckState.WaitForPlcStartFlagAsync），上位机不得自行推进；
//        进入时开启清零监视、等待 200ms 机构停稳后写测试结束标志
//        （TestEndFlag=1，这是对 11 启动请求的唯一应答）；
//        驻留期间轮询 PLC 采集标志（CollectFlag）：
//        11→（启动请求为电平保持值，进到本状态时可能仍为 11）重发 TestEndFlag=1 应答；
//        1→清零完成进入去程；0→PLC 停止请求（对应旧 CollectFlag==0 → Stop）。
//        本状态绝不回写 CollectFlag：该寄存器是 PLC 的请求寄存器，回写 0 会被 PLC
//        当作停止请求，机构刚进清零检查即被中止（现场“运行异常”的根因）；
//        同时消费清零监视样本完成两项检测：
//        - 预载变位（StartCheckEnableZero：|Y| > StartCheckTorqueZero 时写
//          PositionChange_SetPosition + PositionChange_Flag=1 通知 PLC 变位）
//        - 扭矩下降沿（TorqueChecked：Y ≤ 下限×下限百分比时写 TestRunNegFlag=1）
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.TorqueTest.Models;

namespace AppFramework.Module.TorqueTest.States;

/// <summary>
/// 启动前清零检查状态。进入前提为 PLC 已发出 11 采集标志（非上位机自主推进）；
/// 进入时开启清零监视、等待机构停稳后写测试结束标志；
/// 驻留行为为轮询 PLC 采集标志（CollectFlag）：
/// <list type="bullet">
/// <item>11 → 重发 TestEndFlag=1 应答启动请求（电平保持，可能进状态时仍为 11）</item>
/// <item>0 → 触发 <see cref="TorqueTestEvents.StopRequested"/>（PLC 停止请求）</item>
/// <item>1 → 触发 <see cref="TorqueTestEvents.ZeroCheckCompleted"/>（清零完成，进入去程）</item>
/// <item>预载扭矩超阈值 → 写 PLC 变位命令（PositionChange_SetPosition float + Flag=1）</item>
/// <item>扭矩下降沿（≤ 下限×百分比）→ 写 TestRunNegFlag=1（通知 PLC 提前反向）</item>
/// <item>超时/连续读取失败/传感器超量程 → 触发 <see cref="TorqueTestEvents.EmergencyStopRequested"/></item>
/// </list>
/// 约束：本状态不得向 CollectFlag 回写任何值（尤其 0），对 PLC 的应答只走 TestEndFlag=1——
/// 旧程序 StateStartZeroCheck 仅在 Enter 写 TestEndFlag，CollectFlag 始终由 PLC 驱动。
/// </summary>
public sealed class StartZeroCheckState : TorqueTestStateBase
{
    private bool _positionChanged; // 预载变位已下发（对应旧 isChecked，进入时重置）
    private bool _negFlagWritten;  // 下降沿标志已写（对应旧 isRunNegTorqueCheck，进入时重置）
    private bool _startAckSent;    // 启动请求(11)的应答 TestEndFlag=1 已重发
    private bool _startAckErrorLogged; // 应答写失败只记一次，避免离线期刷日志
    private ushort? _lastLoggedFlag;   // 上次记录的采集标志（变化时写诊断日志）

    /// <param name="context">工位上下文</param>
    public StartZeroCheckState(TorqueTestContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => TorqueTestStates.StartZeroCheck;

    /// <inheritdoc />
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        _positionChanged = false;
        _negFlagWritten = false;
        _startAckSent = false;
        _startAckErrorLogged = false;
        // 能进入本状态就说明入口闸门已读到 PLC 的 11（旧程序同样由 PLC 发起而非上位机推进），
        // 无需再等“PLC 已介入”证据；本状态不回写 CollectFlag，读到的 0 即 PLC 的真实停止请求
        _lastLoggedFlag = null;

        // 校验通过进入清零检查：清除本轮抢占领取来源标志（失败回写 5 仅适用于尚在校验态的本轮）
        Context.ResetPreemptiveFlags();

        // 记录测试开始时间（完成状态据此计算 RunTimeSeconds）
        Context.TestStartedAt = DateTime.Now;

        // 单件全链路只留开始/结束两条 Information（中间迁移降 Debug），现场按条码查日志即可还原单件经过
        AppLogger.Info(
            $"[{Context.StationName}] 测试开始：条码 {Context.SerialNumber ?? "-"}（档案 {Context.ProfileName ?? "-"}）",
            "TorqueTest",
            category: LogCategory.Test);

        // 新一轮测试周期：清空上轮遗留的保护请求标志（急停/提前回程），
        // 避免异常复位后新周期被旧标志立即打断
        Context.ResetProtectionState();

        // 开启清零监视：样本入监视缓冲（对应旧程序清空采集队列后由数据回调入队）
        Context.StartZeroCheckMonitoring();

        // 等待机构停稳（对应旧程序 Enter 中的 Task.Delay(200)）
        await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        // 应答 PLC 启动请求（旧程序 StateStartZeroCheck.Enter：TestEndFlag=1），PLC 据此驱动机构开始清零动作
        // 离线降级：本状态驻留在 PLC 已发起的绑定窗口（机构已由 PLC 驱动至启始位、尚未采集），
        // PLC 离线不得阻断转换
        // （否则重设序列号/启动会被离线异常拖入 Error），标志由链路恢复后收到 11 时的应答重发路径补写
        try
        {
            await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.TestEndFlagAddr, 1, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (PlcNotConnectedException)
        {
            AppLogger.Warn($"[{Context.StationName}] PLC 离线，TestEndFlag=1 待链路恢复后由 11 应答路径补写", "TorqueTest", category: LogCategory.Test);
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
            catch (PlcNotConnectedException)
            {
                // 离线快速失败（本轮尚未采集，等待链路恢复）：不计入失败、不触急停，
                // 短延时重试；事件打断（重设序列号/清空）在 PollIntervalMs 内即可完成
                await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (InvalidOperationException)
            {
                // PLC 读取失败（断线重连仍失败）：计数后重试，达到上限转急停
                if (++consecutiveFailures >= Context.MaxConsecutiveReadFailures)
                {
                    Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_ZeroCheckPLCReadFail"], Context.StationNumber, consecutiveFailures);
                    await Context.FireEventAsync(TorqueTestEvents.EmergencyStopRequested).ConfigureAwait(false);
                    return;
                }
                await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // 诊断日志：采集标志变化时记录（现场排查 PLC 握手时序）
            if (_lastLoggedFlag != collectFlag)
            {
                _lastLoggedFlag = collectFlag;
                AppLogger.Debug($"[{Context.StationName}] 清零检查采集标志变化：{collectFlag}", "TorqueTest", category: LogCategory.Test);
            }

            // PLC 启动请求(11) 为电平保持值：入口闸门只读不清，进到本状态时可能仍为 11。
            // 应答只写 TestEndFlag=1（对应旧 StateStartZeroCheck.Enter 的唯一 PLC 写入），
            // 绝不回写 CollectFlag——该寄存器是 PLC 的请求寄存器，回写 0 会被 PLC 当作停止请求，
            // 机构刚进清零检查就被中止（现场“运行异常”的根因）。失败下轮重试
            if (collectFlag == 11 && !_startAckSent)
            {
                try
                {
                    await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.TestEndFlagAddr, 1, cancellationToken)
                        .ConfigureAwait(false);
                    _startAckSent = true;
                    AppLogger.Debug($"[{Context.StationName}] 已应答 PLC 启动请求(11)：TestEndFlag=1", "TorqueTest", category: LogCategory.Test);
                }
                catch (InvalidOperationException ex)
                {
                    if (!_startAckErrorLogged)
                    {
                        _startAckErrorLogged = true;
                        AppLogger.Error($"[{Context.StationName}] 启动应答 TestEndFlag=1 写入失败，下轮重试：{ex.Message}", "TorqueTest", category: LogCategory.Test);
                    }
                }
            }

            // 0=PLC 请求停止（对应旧程序 CollectFlag==0 → Stop）。
            // 上位机在本状态不回写 CollectFlag，读到的 0 必为 PLC 的真实停止请求
            if (collectFlag == 0)
            {
                await Context.FireEventAsync(TorqueTestEvents.StopRequested).ConfigureAwait(false);
                return;
            }

            // 消费清零监视样本：预载变位 + 下降沿检测（对应旧程序变位分支与 CheckTorque 任务；
            // 写入失败重试下轮，不打断清零检查等待）
            try
            {
                await ProcessZeroCheckSamplesAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (PlcNotConnectedException)
            {
                // 离线期间样本写入快速失败：静默降级（缓冲在方法内已先行丢弃，不刷日志）
            }
            catch (InvalidOperationException ex)
            {
                AppLogger.Error($"[{Context.StationName}] 清零检查样本处理写入失败：{ex.Message}", "TorqueTest", category: LogCategory.Test);
            }

            // 1=去程开始（对应旧程序 CollectFlag==1 → RunStatePositive）
            if (collectFlag == 1)
            {
                await Context.FireEventAsync(TorqueTestEvents.ZeroCheckCompleted).ConfigureAwait(false);
                return;
            }

            // 超时保护
            if (DateTime.UtcNow > deadline)
            {
                Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_ZeroCheckTimeout"], Context.StationNumber, Context.RunTimeoutMs);
                await Context.FireEventAsync(TorqueTestEvents.EmergencyStopRequested).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public override Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 关闭清零监视并丢弃残留样本（对应旧程序 Exit 取消检测任务）
        Context.StopZeroCheckMonitoring();
        DrainSamples();
        return Task.CompletedTask;
    }

    /// <summary>
    /// 消费清零监视样本（对应旧程序 Execute 的预载变位分支 + CheckTorque 任务的下降沿检测）：
    /// <list type="bullet">
    /// <item>下降沿：TorqueChecked 且 Y ≤ TorqueLimitLow × TorqueLimitPercentLow 时
    /// 写 TestRunNegFlag=1（只写一次）</item>
    /// <item>预载变位：StartCheckEnableZero 且 |Y| > StartCheckTorqueZero 时，
    /// 采样角度按角度间隔小数位取整，按 TestAngleLow 方向偏移 StartCheckAngleZero
    /// 得到目标角度，写 PositionChange_SetPosition（float）+ PositionChange_Flag=1（只写一次）</item>
    /// </list>
    /// 两项检测均已完成（或未使能）时直接丢弃剩余样本，防止缓冲增长。
    /// </summary>
    private async Task ProcessZeroCheckSamplesAsync(CancellationToken cancellationToken)
    {
        TorqueTestProfileSection? run = Context.RunSettings;
        if (run is null)
        {
            DrainSamples();
            return;
        }

        // 离线时直接丢弃样本：清零检查样本仅在 PLC 在线握手时有意义，
        // 避免逐样本写入抛离线异常刷屏日志及监视缓冲增长
        if (!Context.PlcClient.IsConnected)
        {
            DrainSamples();
            return;
        }

        // 检测均已完结（完成或未使能）时无需继续处理样本
        if ((_negFlagWritten || !run.TorqueChecked) &&
            (_positionChanged || !run.StartCheckEnableZero))
        {
            DrainSamples();
            return;
        }

        // 采样角度取整位数：角度间隔（DegInterval）的小数位数（对应旧 GetDecimalPlaces）
        int decimals = GetDecimalPlaces(run.DegInterval);

        while (Context.TryDequeueZeroCheckSample(out double x, out double y))
        {
            // 下降沿检测（对应旧 CheckTorque：扭矩跌至下限×下限百分比 → 提前反向）
            if (!_negFlagWritten && run.TorqueChecked &&
                y <= run.TorqueLimitLow * run.TorqueLimitPercentLow)
            {
                await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.TestRunNegFlagAddr, 1, cancellationToken)
                    .ConfigureAwait(false);
                _negFlagWritten = true;
            }

            // 预载变位（对应旧 Execute 的 StartCheckEnable_Zero 分支）
            if (!_positionChanged && run.StartCheckEnableZero && Math.Abs(y) > run.StartCheckTorqueZero)
            {
                double xOffset = Math.Round(x, decimals);
                double xTarget = run.AngleLow <= 0
                    ? xOffset - run.StartCheckAngleZero
                    : xOffset + run.StartCheckAngleZero;

                await Context.PlcClient
                    .WriteAsync<float>(Context.Addresses.PositionChangeSetPositionAddr, (float)xTarget, cancellationToken)
                    .ConfigureAwait(false);
                await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.PositionChangeFlagAddr, 1, cancellationToken)
                    .ConfigureAwait(false);
                _positionChanged = true;
            }
        }
    }

    /// <summary>丢弃监视缓冲全部残留样本（防止清零检查长时间驻留时缓冲增长）</summary>
    private void DrainSamples()
    {
        while (Context.TryDequeueZeroCheckSample(out _, out _))
        {
        }
    }

    /// <summary>
    /// 计算数值字符串的小数位数（对应旧程序 GetDecimalPlaces 扩展：
    /// 按角度间隔的小数位对采样角度取整）。
    /// </summary>
    private static int GetDecimalPlaces(double value)
    {
        string text = value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        int dotIndex = text.IndexOf('.');
        return dotIndex >= 0 ? text.Length - dotIndex - 1 : 0;
    }
}
