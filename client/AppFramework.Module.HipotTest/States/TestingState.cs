// ============================================================================
//  文件：TestingState.cs
//  说明：测试执行状态（校验通过即自动进入）。流程：
//        1) 从硬件注册表解析 TH9110 仪表并校验连接状态；
//        2) 前置校验触发方式必须为总线（BUS=2）——只有总线模式才响应总线启动命令，
//           非总线/校验失败按设备故障回退待机并弹错误（不产生产品结果）；
//        3) 订阅仪表数据帧后下发 FUNC:START 触发两步测试（直流耐压 + 绝缘电阻，
//           仪表侧已设 2-3 分钟流程与自动返回测试结果 FETCh:AUTO ON）；
//        4) 等待结果：优先消费仪表「自动返回」结果帧；FETCh? 定时兜底轮询（测试中
//           返回的是状态帧：未完成步骤结论为 "-----" 占位，不作为完成依据）；
//           所有已收集步骤均为终结论（非空且非全 '-'）且 DC/IR 两步齐备才提前完成
//           （判据集中在 HipotResultTracker；仪器实测约 2-3 分钟，不得收帧即完成）；
//           整体超时（档案 OverallTimeoutSeconds，默认 600s）按已收数据合成。
//           循环以 500ms 节流（UI 经 TestElapsed 显示已用时间）；每轮合并新数据后
//           即写上下文步骤结果集（StepResultsUpdated 事件驱动主页卡片测试中实时显示
//           当前步骤实测值，占位 "-----" 字段不覆盖已显示值）；
//           等待期经 IInstrumentHeartbeatControl 挂起统一心跳（仪表忙时不响应
//           探测指令，防误判失联关串口 abort 测试）；
//        5) 收尾：写入步骤结果集与完成时间；无任何结果=设备/通讯故障回退待机，
//           缺失/未完成（占位）结果=按缺失判 NG 进完成态（安全方向）。
//        协议依据：TH9110 使用说明书 VER1.6 §5.2.7（FETCh 族）与 §5.2.8（FUNC:START）。
//        指令文本不写在本文：统一取 Th9110Commands（拼写口径与成对驱动侧表见该文件头）。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.HipotTest.Models;

namespace AppFramework.Module.HipotTest.States;

/// <summary>
/// 测试执行状态。进入即自动触发仪表测试并等待结果返回；
/// 等待期为长流程（2-3 分钟），按自动返回帧优先、FETCh? 兜底、整体超时上限三线并行。
/// 完成判据 = 所有已收集步骤均为终结论（"-----" 占位不算）且 DC/IR 两步齐备。
/// </summary>
public sealed class TestingState : HipotTestStateBase
{
    /// <summary>等待循环节流刻度（500ms：UI 已用时间显示刷新与取消响应粒度）</summary>
    private static readonly TimeSpan StatusTickInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>FETCh? 兜底轮询间隔（自动返回帧为主路径；兜底防漏帧）</summary>
    private static readonly TimeSpan FallbackPollInterval = TimeSpan.FromSeconds(5);

    /// <param name="context">工位上下文</param>
    public TestingState(HipotTestContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => HipotTestStates.Testing;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 新一轮：清上轮错误与显示结果（结果集在收尾时写入）
        Context.ErrorMessage = null;
        Context.TestStartedAt = null;
        Context.TestFinishedAt = null;
        Context.CurrentResult = null;
        Context.SetStepResults([]);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 1) 解析仪表并校验连接状态（设备故障按回退处理：不产生产品结果）
        IInstrumentDevice? instrument = Context.ResolveInstrument();
        if (instrument is null)
        {
            await AbortAsync(LanguageManager.Instance["HIP_Err_InstrumentNotFound"]).ConfigureAwait(false);
            return;
        }

        if (instrument.State != HardwareConnectionState.Connected)
        {
            await AbortAsync(string.Format(LanguageManager.Instance["HIP_Err_InstrumentNotConnected"], instrument.Name)).ConfigureAwait(false);
            return;
        }

        // 2) 总线触发模式前置校验（只有 BUS 模式才响应总线启动命令；连接握手已自动切换，此处防中途被改）
        string triggerMode;
        try
        {
            triggerMode = (await instrument.QueryAsync(Th9110Commands.TriggerModeQuery, cancellationToken).ConfigureAwait(false)).Trim();
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            await AbortAsync(string.Format(LanguageManager.Instance["HIP_Err_TriggerCheckFailed"], ex.Message)).ConfigureAwait(false);
            return;
        }

        if (triggerMode != Th9110Commands.TriggerModeBusValue)
        {
            await AbortAsync(string.Format(LanguageManager.Instance["HIP_Err_WrongTriggerMode"], instrument.Name)).ConfigureAwait(false);
            return;
        }

        // 3) 订阅仪表数据帧并触发测试
        // 测试流程中仪表只自动返回结果帧、不响应 *IDN? 等查询指令（实测）：
        // 挂起统一心跳探测，防「探测超时误判失联→关串口 abort 本测试」与
        // 探测占单查询等待槽误吞结果帧；ExecuteAsync 退出（含异常/取消）自动解除。
        using IDisposable? heartbeatLease = (instrument as IInstrumentHeartbeatControl)?.SuppressHeartbeat();
        Context.BeginCapture(instrument);
        HipotResultTracker tracker = new();
        string? lastQueryError = null;
        try
        {
            try
            {
                await instrument.SendAsync(Th9110Commands.StartTest, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                await AbortAsync(string.Format(LanguageManager.Instance["HIP_Err_TriggerFailed"], ex.Message)).ConfigureAwait(false);
                return;
            }

            Context.TestStartedAt = DateTime.Now;
            // 单件全链路只留开始/结束两条 Information（中间迁移降 Debug），现场按条码查日志即可还原单件经过
            AppLogger.Info(
                $"[{Context.StationName}] 测试开始：条码 {Context.SerialNumber ?? "-"}（档案 {Context.ProfileName ?? "-"}，"
                + $"仪器 {instrument.Name}）",
                "HipotTest", category: LogCategory.Test);
            AppLogger.Debug($"[{Context.StationName}] 已触发仪表「{instrument.Name}」测试（总线模式），等待结果返回", "HipotTest", category: LogCategory.Test);

            // 4) 等待结果：自动返回帧优先；FETCh? 定时兜底；整体超时上限
            int timeoutSeconds = Context.RunSettings?.OverallTimeoutSeconds > 0
                ? Context.RunSettings!.OverallTimeoutSeconds
                : 600;
            DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            DateTime nextFallbackPoll = DateTime.UtcNow.Add(FallbackPollInterval);

            while (!cancellationToken.IsCancellationRequested)
            {
                // 4.1) 消费仪表自动返回帧（一帧可含多步，按分号拆段）；有合并即刷实时结果
                if (DrainCapturedFrames(tracker))
                {
                    Context.SetStepResults(tracker.Snapshot());
                }

                // 4.2) 步骤结果全部收到终结论（非 "-----" 占位）→ 提前完成（正常路径）
                if (tracker.IsTestFinished)
                {
                    break;
                }

                DateTime now = DateTime.UtcNow;
                if (now > deadline)
                {
                    // 整体超时兜底：按已收数据合成（缺失/未完成步骤判 NG）
                    AppLogger.Warn($"[{Context.StationName}] 测试等待超过 {timeoutSeconds}s 未收到全部步骤的终结论（占位未完成），按已收数据合成", "HipotTest", category: LogCategory.Test);
                    break;
                }

                // 4.3) FETCh? 兜底轮询（节流；仪器忙时查询失败不中断等待，记录末次错误）
                if (now >= nextFallbackPoll)
                {
                    nextFallbackPoll = now.Add(FallbackPollInterval);
                    try
                    {
                        string response = await instrument.QueryAsync(Th9110Commands.FetchResults, cancellationToken).ConfigureAwait(false);
                        tracker.Merge(HipotTestResponseParser.Parse(response));

                        // 兜底轮询也刷实时结果：自动终帧未到时，测试中状态帧的已完成步骤
                        // 实测值同样经快照同步到主页卡片（占位步骤不覆盖已显示值由 UI 侧保证）
                        Context.SetStepResults(tracker.Snapshot());
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        lastQueryError = ex.Message;
                    }
                }

                // 4.4) 500ms 节流刻度（UI 经上下文 TestElapsed 显示已用时间）
                await Task.Delay(StatusTickInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // 状态机停止/转换打断：不补事件（引擎取消驻留任务属正常路径）
            return;
        }
        finally
        {
            Context.EndCapture();
        }

        // 5) 收尾：排空残余帧 → 写步骤结果集与完成时间
        DrainCapturedFrames(tracker);
        IReadOnlyList<HipotStepResult> finalSteps = tracker.Snapshot();
        Context.SetStepResults(finalSteps);
        Context.TestFinishedAt = DateTime.Now;

        if (finalSteps.Count == 0)
        {
            // 无任何结果 = 设备/通讯故障而非产品判定：提示后回退待机，不上报产品结果
            string message = lastQueryError is null
                ? LanguageManager.Instance["HIP_Err_NoResultReceived"]
                : string.Format(LanguageManager.Instance["HIP_Err_ReadResultFailed"], lastQueryError);
            await AbortAsync(message).ConfigureAwait(false);
            return;
        }

        if (!tracker.IsTestFinished)
        {
            AppLogger.Warn($"[{Context.StationName}] 结果未收满终结论（已收 {finalSteps.Count} 步），按缺失/未完成步骤判 NG", "HipotTest", category: LogCategory.Test);
        }

        await Context.FireEventAsync(HipotTestEvents.TestCompleted).ConfigureAwait(false);
    }

    /// <summary>设备故障/前置失败回退：置错误（弹窗上报）并触发 Reset 回待机（不产生产品结果）。</summary>
    private async Task AbortAsync(string message)
    {
        Context.ErrorMessage = message;
        Context.TestStartedAt = null;
        Context.TestFinishedAt = null;
        await Context.FireEventAsync(HipotTestEvents.Reset).ConfigureAwait(false);
    }

    /// <summary>排空捕获缓冲并逐帧合并到结果聚合器；返回是否消费到至少一帧。</summary>
    private bool DrainCapturedFrames(HipotResultTracker tracker)
    {
        bool consumed = false;
        while (Context.TryDequeueCapturedFrame(out string frame))
        {
            tracker.Merge(HipotTestResponseParser.Parse(frame));
            consumed = true;
        }

        return consumed;
    }
}
