// ============================================================================
//  文件：RunningState.cs
//  说明：测试运行状态（等待触发 → 运行采集 → 结束）。
//        · 软件触发模式：武装轮询快照，按普通/双 IO（默认启动+原点，可配功能位/物理端子）
//          条件满足且联锁通过后发 F3-00 启动脉冲并确认进入运行；步序条件触发由软件按需发 F3-00/F4；
//        · 混合/IO 模式：不发软件触发，等待压机由 IO 启动后开始采集；
//        · 运行态：按目标频率读快照块（信号）与曲线微块（曲线），检测结束/NG/异常；
//        · 结束：读结果块确认收尾 → RunCompleted 交由 CompletedState 稳态/判定/保存；
//        · 超时/通讯中断：带 AbortReason 进入 Completed 保存异常记录；武装等待超时/触发失败回 Wait。
// ============================================================================

using System.Diagnostics;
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

public sealed class RunningState : ServoPressStateBase
{
    public RunningState(ServoPressContext context) : base(context)
    {
    }

    public override string Name => ServoPressStates.Running;

    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        ServoPressStationSection station = Context.StationSection;
        int maxConsecutiveReadFailures = Math.Clamp(station.OfflineFailureThreshold, 1, 20);
        IServoPressTransport? transport = Context.Transport;
        if (transport is null || !transport.IsConnected)
        {
            Context.ErrorMessage = LanguageManager.Instance["SP_Err_PlcNotConnected"];
            await Context.FireEventAsync(ServoPressEvents.PlcLost).ConfigureAwait(false);
            return;
        }

        // ---------------- 阶段 1：等待启动/触发 ----------------
        DateTimeOffset enterAt = DateTimeOffset.Now;
        ServoPressSoftwareTrigger trigger = new();
        int consecutiveFailures = 0;
        bool started = false;
        DateTimeOffset armedSince = enterAt;
        bool softwareEnableAttempted = false;

        while (!cancellationToken.IsCancellationRequested && !started)
        {
            ServoPressSnapshot snapshot;
            try
            {
                snapshot = await Context.Sampler.PollSnapshotAsync(transport, cancellationToken).ConfigureAwait(false);
                consecutiveFailures = 0;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                AppLogger.Warn($"[{Context.StationName}] 武装轮询失败（{consecutiveFailures}/{maxConsecutiveReadFailures}）：{ex.Message}", "ServoPress", category: LogCategory.Test);
                if (consecutiveFailures >= maxConsecutiveReadFailures)
                {
                    Context.ErrorMessage = LanguageManager.Instance["SP_Err_PlcLost"];
                    await Context.FireEventAsync(ServoPressEvents.PlcLost).ConfigureAwait(false);
                    return;
                }
                await Task.Delay(Math.Max(20, station.ArmedPollIntervalMs), cancellationToken).ConfigureAwait(false);
                continue;
            }

            DateTimeOffset now = DateTimeOffset.Now;

            // 压机已经由 IO 启动（混合/IO 模式或外部已启动）
            if (IsPressRunning(snapshot))
            {
                Context.BeginNewRun();
                Context.TestStartedAt = DateTime.Now;
                started = true;
                break;
            }

            if (station.TriggerMode == ServoPressTriggerMode.Software)
            {
                // 压机配置为软件使能（P0-03=2）且当前未使能：尝试发送一次软件使能命令（不重复刷写）
                if (!softwareEnableAttempted && snapshot.State == (int)ServoDriverState.Disable && station.EnableMode == 2)
                {
                    softwareEnableAttempted = true;
                    try
                    {
                        await ServoPressCommandExecutor.EnableSoftwareAsync(transport, cancellationToken).ConfigureAwait(false);
                        Context.TriggerStatusText = "已发送软件使能命令";
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"[{Context.StationName}] 软件使能失败：{ex.Message}", "ServoPress", category: LogCategory.Test);
                    }
                }

                bool serialValid = !station.RequireSerialNumberBeforeStart || !string.IsNullOrWhiteSpace(Context.SerialNumber);
                (bool ok, string reason) = ServoPressArmInterlock.Check(snapshot, station, Context.ProfileDownloaded, serialValid);
                if (ok)
                {
                    if (!trigger.IsLatched && string.IsNullOrEmpty(Context.TriggerStatusText))
                    {
                        Context.TriggerStatusText = "已武装，等待启动信号";
                    }
                    ServoPressTriggerDecision decision = trigger.Evaluate(snapshot, station, now);
                    Context.TriggerStatusText = decision == ServoPressTriggerDecision.Trigger
                        ? "已检测启动信号，发送启动命令"
                        : "已武装，等待启动信号" + (station.TriggerLogic == ServoPressSoftwareTriggerLogic.DualIo ? "（双IO）" : string.Empty);

                    if (decision == ServoPressTriggerDecision.Trigger)
                    {
                        (bool accepted, string? failReason) = await SendStartTriggerAndConfirmAsync(transport, station, cancellationToken).ConfigureAwait(false);
                        if (!accepted)
                        {
                            Context.EndRun();
                            Context.ErrorMessage = failReason ?? "触发未被压机接受";
                            Context.ProfileDownloaded = false;
                            Context.SerialNumber = null;
                            Context.TriggerStatusText = Context.ErrorMessage;
                            await Context.FireEventAsync(ServoPressEvents.Reset).ConfigureAwait(false);
                            return;
                        }
                        started = true;
                        break;
                    }
                }
                else
                {
                    trigger.Reset();
                    Context.TriggerStatusText = reason;
                }
            }
            else
            {
                Context.TriggerStatusText = "IO/混合触发模式：等待压机启动";
            }

            int armTimeoutMs = station.TriggerArmTimeoutMs;
            if (armTimeoutMs > 0 && (now - armedSince).TotalMilliseconds >= armTimeoutMs)
            {
                Context.ErrorMessage = "等待启动信号超时，请重新扫码";
                Context.ProfileDownloaded = false;
                Context.SerialNumber = null;
                Context.TriggerStatusText = Context.ErrorMessage;
                await Context.FireEventAsync(ServoPressEvents.Reset).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Math.Max(5, station.ArmedPollIntervalMs), cancellationToken).ConfigureAwait(false);
        }

        if (!started)
        {
            return;
        }

        // ---------------- 阶段 2：运行采集 ----------------
        double signalPeriodMs = Math.Max(5, station.SignalPollIntervalMs);
        double curvePeriodMs = 1000.0 / Math.Clamp(station.CurveSampleRateHz, 1, 250);
        bool microCurve = curvePeriodMs + 0.5 < signalPeriodMs;
        int timeoutMs = (Context.RunSettings?.OverallTimeoutSeconds ?? 300) * 1000;
        Stopwatch runWatch = Stopwatch.StartNew();
        double nextSignalMs = 0;
        double nextCurveMs = 0;
        int lastAdvancedStep = 1;
        string? abortReason = null;
        consecutiveFailures = 0;

        while (!cancellationToken.IsCancellationRequested)
        {
            if (runWatch.ElapsedMilliseconds >= timeoutMs)
            {
                abortReason = "测试超时";
                break;
            }

            double elapsed = runWatch.Elapsed.TotalMilliseconds;
            bool didWork = false;

            try
            {
                // 高优先级：先读实时信号快照块（结束/报警/步序延迟优先），再补曲线微块
                if (elapsed >= nextSignalMs)
                {
                    ServoPressSnapshot snapshot = await Context.Sampler.PollSnapshotAsync(transport, cancellationToken).ConfigureAwait(false);
                    nextSignalMs = runWatch.Elapsed.TotalMilliseconds + signalPeriodMs;
                    didWork = true;
                    consecutiveFailures = 0;

                    // 1) 产品 NG / 设备安全异常 → 立即结束（CompletedState 读稳态/判定）
                    if (snapshot.State is (int)ServoDriverState.ProductNg
                        or (int)ServoDriverState.Pause
                        or (int)ServoDriverState.EmergencyStop
                        or (int)ServoDriverState.LightCurtainTrigger
                        or (int)ServoDriverState.ServoError
                        || snapshot.IsNgSignal || snapshot.IsFaultState)
                    {
                        break;
                    }

                    // 2) 步间等待：软件模式下按下一步触发条件推进（F3/F4）
                    if (snapshot.State == (int)ServoDriverState.WaitForNextStep && !snapshot.IsBusy)
                    {
                        bool handledStep = await TryAdvanceNextStepAsync(
                            transport, station, Context.RunSettings, snapshot, lastAdvancedStep, cancellationToken).ConfigureAwait(false);
                        if (handledStep)
                        {
                            lastAdvancedStep = NextActiveStepNumber(Context.RunSettings, snapshot.CurrentStep) ?? lastAdvancedStep;
                            continue;
                        }
                    }

                    // 3) 正常结束候选：待机/任务完成/OK 位/动作完成位且非 BUSY
                    bool endCandidate = !snapshot.IsBusy && (snapshot.State is (int)ServoDriverState.StandbyAuto or (int)ServoDriverState.WaitForNextStep
                        || snapshot.IsOkSignal || snapshot.IsActionComplete);
                    if (endCandidate)
                    {
                        // 读结果块确认曲线采集信号已回 0（步间等待时该信号仍为 1，避免误判结束）
                        ServoPressSnapshot resultSnapshot = await Context.Sampler.PollResultAsync(transport, cancellationToken).ConfigureAwait(false);
                        bool nextStepExists = NextActiveStepNumber(Context.RunSettings, snapshot.CurrentStep) is not null;
                        if (resultSnapshot.CurveCaptureSignal == 0
                            && (!nextStepExists || snapshot.CurrentStep >= LastActiveStepNumber(Context.RunSettings)))
                        {
                            break;
                        }
                    }
                }

                if (microCurve && runWatch.Elapsed.TotalMilliseconds >= nextCurveMs)
                {
                    await Context.Sampler.PollCurveAsync(transport, cancellationToken).ConfigureAwait(false);
                    nextCurveMs = runWatch.Elapsed.TotalMilliseconds + curvePeriodMs;
                    didWork = true;
                    consecutiveFailures = 0;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                consecutiveFailures++;
                AppLogger.Warn($"[{Context.StationName}] 运行采样失败（{consecutiveFailures}/{maxConsecutiveReadFailures}）：{ex.Message}", "ServoPress", category: LogCategory.Test);
                if (consecutiveFailures >= maxConsecutiveReadFailures)
                {
                    abortReason = $"通讯中断：{ex.Message}";
                    break;
                }
            }

            if (!didWork)
            {
                await Task.Delay(1, cancellationToken).ConfigureAwait(false);
            }
        }

        Context.EndRun();
        if (!string.IsNullOrWhiteSpace(abortReason))
        {
            Context.AbortReason = abortReason;
        }
        Context.TriggerStatusText = "运行结束，读取稳态结果";
        await Context.FireEventAsync(ServoPressEvents.RunCompleted).ConfigureAwait(false);
    }

    private static bool IsPressRunning(ServoPressSnapshot snapshot) =>
        snapshot.IsBusy
        || snapshot.CurrentStep > 0
        || snapshot.State is (int)ServoDriverState.ApproachingTheTargetPosition
            or (int)ServoDriverState.PidBuildUpPressure
            or (int)ServoDriverState.PidMaintainedPressure
            or (int)ServoDriverState.ConstantPressureDown
            or (int)ServoDriverState.MaintainedPosition
            or (int)ServoDriverState.GoBack
            or (int)ServoDriverState.GoBackToOriginal;

    private async Task<(bool Accepted, string? FailReason)> SendStartTriggerAndConfirmAsync(
        IServoPressTransport transport,
        ServoPressStationSection station,
        CancellationToken cancellationToken)
    {
        Context.BeginNewRun();
        Context.TestStartedAt = DateTime.Now;

        try
        {
            await ServoPressCommandExecutor.TriggerRunAsync(transport, station, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return (false, $"发送启动触发失败：{ex.Message}");
        }

        Stopwatch sw = Stopwatch.StartNew();
        int confirmMs = Math.Clamp(station.TriggerConfirmTimeoutMs, 100, 10000);
        while (sw.ElapsedMilliseconds < confirmMs)
        {
            await Task.Delay(Math.Min(Math.Max(5, station.SignalPollIntervalMs), 20), cancellationToken).ConfigureAwait(false);
            try
            {
                ServoPressSnapshot snapshot = await Context.Sampler.PollSnapshotAsync(transport, cancellationToken).ConfigureAwait(false);
                if (IsPressRunning(snapshot))
                {
                    return (true, null);
                }
                if (snapshot.IsFaultState || snapshot.State == (int)ServoDriverState.ProductNg)
                {
                    return (false, "压机进入 NG/异常状态，触发未生效");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 确认期间单次读取失败继续重试，由超时兜底
            }
        }

        return (false, "触发未被压机接受（超时未进入运行状态）");
    }

    private async Task<bool> TryAdvanceNextStepAsync(
        IServoPressTransport transport,
        ServoPressStationSection station,
        ServoPressProfileSection? profile,
        ServoPressSnapshot snapshot,
        int lastAdvancedStep,
        CancellationToken cancellationToken)
    {
        if (station.TriggerMode != ServoPressTriggerMode.Software || profile is null)
        {
            return false;
        }

        ServoPressStep? next = FindNextActiveStep(profile, snapshot.CurrentStep);
        if (next is null || next.StepSortNumber <= lastAdvancedStep)
        {
            return false;
        }

        try
        {
            switch ((ServoStepTriggerCondition)next.StepTriggerConditions)
            {
                case ServoStepTriggerCondition.StartSignalTrigger:
                    await ServoPressCommandExecutor.TriggerRunAsync(transport, station, cancellationToken).ConfigureAwait(false);
                    Context.TriggerStatusText = $"步骤 {next.StepSortNumber}：已发送启动信号触发";
                    return true;
                case ServoStepTriggerCondition.ParameterTrigger:
                    await ServoPressCommandExecutor.TriggerStepAsync(transport, station, next.StepSortNumber, cancellationToken).ConfigureAwait(false);
                    Context.TriggerStatusText = $"步骤 {next.StepSortNumber}：已发送独立参数触发";
                    return true;
                default:
                    // 自动触发由压机推进，软件不写命令
                    return false;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[{Context.StationName}] 步骤 {next.StepSortNumber} 触发命令失败：{ex.Message}", "ServoPress", category: LogCategory.Test);
            return false;
        }
    }

    private static ServoPressStep? FindNextActiveStep(ServoPressProfileSection profile, int currentStep) =>
        profile.ActiveSteps.FirstOrDefault(s => s.StepSortNumber > currentStep);

    private static int? NextActiveStepNumber(ServoPressProfileSection? profile, int currentStep) =>
        profile is null ? null : FindNextActiveStep(profile, currentStep)?.StepSortNumber;

    private static int LastActiveStepNumber(ServoPressProfileSection? profile) =>
        profile is null || profile.ActiveSteps.Count == 0 ? 0 : profile.ActiveSteps[^1].StepSortNumber;
}
