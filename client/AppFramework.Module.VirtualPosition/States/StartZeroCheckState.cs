// ============================================================================
//  文件：StartZeroCheckState.cs
//  说明：启动前清零检查状态。对齐旧虚位程序 StateStartZeroCheck 语义：
//        入口前提：只能由 PLC 发送 11 采集标志驱动进入（闸门见
//        SequenceCheckState.WaitForPlcStartFlagAsync），上位机不得自行推进；
//        本状态对 PLC 的写入只有一条链路——预载变位：
//          PositionChange_SetPosition(float) + PositionChange_Flag=1；
//        驻留期间轮询 PLC 采集标志（CollectFlag）：
//        0→PLC 停止请求（对应旧 CollectFlag==0 → Stop）；
//        1→清零完成进入去程（对应旧 CollectFlag==1 → RunStatePositive）；
//        11→PLC 启动请求（电平保持），本状态不应答、继续留守。
//        与旧虚位程序 StateStartZeroCheck 的写入集合对齐（不写任何握手标志）：
//        - 不回写 CollectFlag：该寄存器是 PLC 的请求寄存器，回写 0 会被 PLC 当作
//          停止请求，还会盖掉 PLC 刚写下的 1（去程），机构刚进清零检查即被中止；
//        - 不写 ScanFlag：扫码应答由 SequenceCheckState 负责；
//        - 不写 TestEndFlag：旧虚位程序清零段不写它，TestEndFlag=1 由去程/回程/
//          二次去程/完成状态进入时写出（对应旧 RunStatePositive/PositiveBack/
//          Negative/Completed 的 Enter）；
//        - 不写 TestRunNegFlag：下降沿提前反向只在旧程序运行态检测，清零段不做。
//        唯一会写 CollectFlag=0 的是旧 StateStop.BindSN 的“已有二维码”复用路径
//        （且发生在进清零检查之前，不在本状态内）。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.VirtualPosition.Models;

namespace AppFramework.Module.VirtualPosition.States;

/// <summary>
/// 启动前清零检查状态。进入前提为 PLC 已发出 11 采集标志（非上位机自主推进）；
/// 进入时开启清零监视并轮询 PLC 采集标志（CollectFlag）：
/// <list type="bullet">
/// <item>0 → 触发 <see cref="VirtualPositionEvents.StopRequested"/>（PLC 停止请求）</item>
/// <item>1 → 触发 <see cref="VirtualPositionEvents.ZeroCheckCompleted"/>（清零完成，进入去程）</item>
/// <item>11 → 启动请求为电平保持值，本状态不应答，继续留守等 0/1</item>
/// <item>预载力值超阈值 → 写 PLC 变位命令（PositionChange_SetPosition float + Flag=1）</item>
/// <item>超时/连续读取失败/传感器超量程 → 触发 <see cref="VirtualPositionEvents.EmergencyStopRequested"/></item>
/// </list>
/// 约束：本状态是纯监视段，除预载变位外不向 PLC 写任何标志——
/// CollectFlag/ScanFlag/TestEndFlag/TestRunNegFlag 一律不写，
/// 与旧虚位程序 StateStartZeroCheck 的写入集合一致。
/// </summary>
public sealed class StartZeroCheckState : VirtualPositionStateBase
{
    private bool _positionChanged; // 预载变位已下发（对应旧 isChecked，进入时重置）
    private ushort? _lastLoggedFlag;   // 上次记录的采集标志（变化时写诊断日志）

    /// <param name="context">工位上下文</param>
    public StartZeroCheckState(VirtualPositionContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => VirtualPositionStates.StartZeroCheck;

    /// <inheritdoc />
    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        _positionChanged = false;
        // 能进入本状态就说明入口闸门已读到 PLC 的 11（旧程序同样由 PLC 发起而非上位机推进），
        // 无需再等“PLC 已介入”证据；本状态不写任何握手标志，读到的 0 即 PLC 的真实停止请求
        _lastLoggedFlag = null;

        // 校验通过进入清零检查：清除本轮抢占领取来源标志（失败回写 5 仅适用于尚在校验态的本轮）
        Context.ResetPreemptiveFlags();

        // 记录测试开始时间（完成状态据此计算 RunTimeSeconds）
        Context.TestStartedAt = DateTime.Now;

        // 单件全链路只留开始/结束两条 Information（中间迁移降 Debug），现场按条码查日志即可还原单件经过
        AppLogger.Info(
            $"[{Context.StationName}] 测试开始：条码 {Context.SerialNumber ?? "-"}（档案 {Context.ProfileName ?? "-"}）",
            "VirtualPosition",
            category: LogCategory.Test);

        // 新一轮测试周期：清空上轮遗留的保护请求标志（急停/提前回程），
        // 避免异常复位后新周期被旧标志立即打断
        Context.ResetProtectionState();

        // 开启清零监视：样本入监视缓冲（对应旧程序清空采集队列后由数据回调入队）
        // 旧虚位程序 Enter 不写任何 PLC 标志、也不延时；TestEndFlag=1 由后续运行态写出，
        // 故此处不再等待 200ms、不再写测试结束标志
        Context.StartZeroCheckMonitoring();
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
                    await Context.FireEventAsync(VirtualPositionEvents.EmergencyStopRequested).ConfigureAwait(false);
                    return;
                }
                await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            // 诊断日志：采集标志变化时记录（现场排查 PLC 握手时序）
            if (_lastLoggedFlag != collectFlag)
            {
                _lastLoggedFlag = collectFlag;
                AppLogger.Debug($"[{Context.StationName}] 清零检查采集标志变化：{collectFlag}", "VirtualPosition", category: LogCategory.Test);
            }

            // 11=PLC 启动请求（电平保持）：入口闸门只读不清，进到本状态时通常仍为 11。
            // 旧虚位程序清零段不写任何握手标志（TestEndFlag=1 由运行态进入时写），
            // 此处同样不应答，继续留守等 PLC 写 0（停止）或 1（去程）

            // 0=PLC 请求停止（对应旧程序 CollectFlag==0 → Stop）。
            // 上位机在本状态不写 CollectFlag，读到的 0 必为 PLC 的真实停止请求
            if (collectFlag == 0)
            {
                await Context.FireEventAsync(VirtualPositionEvents.StopRequested).ConfigureAwait(false);
                return;
            }

            // 消费清零监视样本：只做预载变位（对应旧程序 Execute 的变位分支；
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
                AppLogger.Error($"[{Context.StationName}] 清零检查样本处理写入失败：{ex.Message}", "VirtualPosition", category: LogCategory.Test);
            }

            // 1=去程开始（对应旧程序 CollectFlag==1 → RunStatePositive）
            if (collectFlag == 1)
            {
                await Context.FireEventAsync(VirtualPositionEvents.ZeroCheckCompleted).ConfigureAwait(false);
                return;
            }

            // 超时保护
            if (DateTime.UtcNow > deadline)
            {
                Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_ZeroCheckTimeout"], Context.StationNumber, Context.RunTimeoutMs);
                await Context.FireEventAsync(VirtualPositionEvents.EmergencyStopRequested).ConfigureAwait(false);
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
    /// 消费清零监视样本（对应旧虚位程序 Execute 的预载变位分支）：
    /// StartCheckEnableZero 且 |Y| > StartCheckTorqueZero 时，采样角度按角度间隔小数位取整，
    /// 按 TestAngleLow 方向偏移 StartCheckAngleZero 得到目标角度，
    /// 写 PositionChange_SetPosition（float）+ PositionChange_Flag=1（只写一次）。
    /// 旧虚位程序清零段不做下降沿检测（TestRunNegFlag 只在运行态写），此处同样不写。
    /// 变位完成（或未使能）时直接丢弃剩余样本，防止缓冲增长。
    /// </summary>
    private async Task ProcessZeroCheckSamplesAsync(CancellationToken cancellationToken)
    {
        VirtualPositionProfileSection? run = Context.RunSettings;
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

        // 预载变位已完成（或未使能）时无需继续处理样本
        if (_positionChanged || !run.StartCheckEnableZero)
        {
            DrainSamples();
            return;
        }

        // 采样角度取整位数：角度间隔（DegInterval）的小数位数（对应旧 GetDecimalPlaces）
        int decimals = GetDecimalPlaces(run.DegInterval);

        while (Context.TryDequeueZeroCheckSample(out double x, out double y))
        {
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
