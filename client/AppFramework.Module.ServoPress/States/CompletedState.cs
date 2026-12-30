// ============================================================================
//  文件：CompletedState.cs
//  说明：测试完成状态（结果驻留）。
//        进入时：
//          1) 结果块稳态读取（窗口 500ms/超时 5s，连续两次一致）；失败降级软件采样；
//          2) 数据链评估（压机侧结果优先；压机 OK 才启用软件范围判定；显示单位投影）；
//          3) 写入 Context.LastEvaluation / CurrentResult / 测试完成时间；
//        驻留期间：①总结果 NG 且配置了蜂鸣器输出点时，向该 P5 输出功能寄存器写 0x10
//        强制触发、到时（默认 1000ms）后写回原值；②若启用“运行结束后延迟自动零漂校正”，
//        延迟到点后执行一次零漂校正（F3-09 脉冲）；离开完成态/停机时由状态机取消。
//        其余时间无行为，等待主页“报警清除/复位回原”或清码复位回 Wait。
// ============================================================================

using System.Diagnostics;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.States;

public sealed class CompletedState : ServoPressStateBase
{
    public CompletedState(ServoPressContext context) : base(context)
    {
    }

    public override string Name => ServoPressStates.Completed;

    public override async Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        ServoPressStationSection station = Context.StationSection;
        ServoPressSnapshot snapshot = Context.LatestSnapshot;
        IServoPressTransport? transport = Context.Transport;

        // 1) 结果稳态读取（默认窗口 500ms / 超时 5s；连续两次关键值一致才接受）
        if (transport is not null && transport.IsConnected && Context.Sampler.CurvePointCount >= 0)
        {
            try
            {
                snapshot = await Context.Sampler.PollResultAsync(transport, cancellationToken).ConfigureAwait(false);
                Stopwatch sw = Stopwatch.StartNew();
                int settleMs = Math.Clamp(station.ResultSettleMs, 0, 5000);
                int timeoutMs = Math.Clamp(station.ResultSettleTimeoutMs, 100, 30000);
                double prevMax = snapshot.MaxPressureKg;
                double prevEnd = snapshot.EndPressureKg;
                double prevMaxPos = snapshot.MaxPositionMm;
                double prevEndPos = snapshot.EndPositionMm;
                bool stable = settleMs == 0;

                while (!stable && sw.ElapsedMilliseconds < timeoutMs)
                {
                    int delay = Math.Min(settleMs, (int)Math.Max(10, timeoutMs - sw.ElapsedMilliseconds));
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    snapshot = await Context.Sampler.PollResultAsync(transport, cancellationToken).ConfigureAwait(false);
                    stable = snapshot.MaxPressureKg == prevMax
                        && snapshot.EndPressureKg == prevEnd
                        && snapshot.MaxPositionMm == prevMaxPos
                        && snapshot.EndPositionMm == prevEndPos;
                    prevMax = snapshot.MaxPressureKg;
                    prevEnd = snapshot.EndPressureKg;
                    prevMaxPos = snapshot.MaxPositionMm;
                    prevEndPos = snapshot.EndPositionMm;
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"[{Context.StationName}] 结果稳态读取失败，降级使用软件采样：{ex.Message}", "ServoPress", category: LogCategory.Test);
                snapshot = Context.LatestSnapshot;
            }
        }

        // 2) 数据链评估
        ProcessingGraphEngine engine = Context.GraphEngine ?? new ProcessingGraphEngine(new DataProcessingToolRegistry());
        ServoPressProfileSection? profile = Context.RunSettings;
        CurveData curve = Context.Sampler.GetCurveData();
        ServoPressEvaluation evaluation = ServoPressResultEvaluator.Evaluate(
            engine,
            Context.Profile?.DataGraph,
            profile,
            curve,
            snapshot,
            Context.Sampler.StepSamples,
            station,
            Context.AbortReason);

        Context.TestFinishedAt = DateTime.Now;
        Context.TestStartedAt ??= Context.TestFinishedAt;
        Context.LastEvaluation = evaluation;
        Context.TriggerStatusText = evaluation.PressResult switch
        {
            ServoPressPressResult.Ok => evaluation.SoftwareJudgmentApplied ? "软件数据链判定完成" : "压机 OK",
            ServoPressPressResult.Ng => $"压机 NG：{evaluation.PressReason}",
            _ => $"压机异常：{evaluation.PressReason}"
        };
        // 运行元数据（供持久化贡献写出 运行数据.json / 压装步序.csv）
        string metadataJson = ServoPressRunMetadata.BuildJson(
            profile,
            station,
            snapshot,
            evaluation,
            Context.Sampler.StepSamples,
            Context.SerialNumber,
            Context.ProfileName,
            Context.TestStartedAt ?? Context.TestFinishedAt ?? DateTime.Now,
            Context.TestFinishedAt ?? DateTime.Now,
            curve.Count);
        foreach (PersistenceRequest request in evaluation.ExecutionResult.PersistenceRequests)
        {
            request.Entries.Add(new PersistenceEntry
            {
                SourceName = ServoPressRunMetadata.EntryName,
                Kind = DataKind.String,
                StringValue = metadataJson
            });
        }

        Context.CurrentResult = evaluation.ExecutionResult;

        AppLogger.Info(
            $"[{Context.StationName}] 测试完成：总结果 {(evaluation.ExecutionResult.OverallOk ? "OK" : "NG")}"
            + $"（压机={evaluation.PressResult}，判定来源={evaluation.JudgeSource}，NG码={evaluation.NgCode}，"
            + $"条码 {Context.SerialNumber ?? "-"}，曲线点 {curve.Count}，峰值压力 {evaluation.MaxPressureKg:F0}kg / 结束压力 {evaluation.FinalPressureKg:F0}kg，"
            + $"稳态来源={(evaluation.StableValuesFromPressRegisters ? "压机结果块" : "软件采样降级")}）",
            "ServoPress", category: LogCategory.Test);
    }

    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        ServoPressStationSection station = Context.StationSection;

        // NG 蜂鸣：仅总结果 NG（异常中止不回传结果、不进本态，故不响）触发；
        // 写 0x10 强制输出、到时写回原值，中途取消由执行器 finally 兜底回写。
        ServoPressEvaluation? evaluation = Context.LastEvaluation;
        if (station.NgBuzzerOutputCode.Length > 0 && evaluation is not null && !evaluation.ExecutionResult.OverallOk)
        {
            IServoPressTransport? buzzerTransport = Context.Transport;
            ServoPressRegisterDescriptor? buzzerRegister = ServoPressRegisterCatalog.Find(station.NgBuzzerOutputCode);
            if (buzzerTransport is { IsConnected: true } && buzzerRegister is not null)
            {
                try
                {
                    await ServoPressCommandExecutor.ForceOutputPulseAsync(
                        buzzerTransport, (ushort)buzzerRegister.Address, 0x10, station.NgBuzzerDurationMs, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    // 离开完成态/停机属正常取消（原值已回写）
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"[{Context.StationName}] NG 蜂鸣器触发失败：{ex.Message}", "ServoPress", category: LogCategory.Test);
                }
            }
        }

        if (!station.AutoZeroDriftEnabled)
        {
            return;
        }

        int delayMs = Math.Clamp(station.AutoZeroDriftDelayMs, 0, 600000);
        try
        {
            if (delayMs > 0)
            {
                await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
            }

            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            IServoPressTransport? transport = Context.Transport;
            if (transport is null || !transport.IsConnected)
            {
                AppLogger.Warn($"[{Context.StationName}] 运行结束后自动零漂校正已跳过：压机未连接", "ServoPress", category: LogCategory.Test);
                return;
            }

            await ServoPressCommandExecutor.ZeroDriftCorrectionAsync(transport, station, cancellationToken).ConfigureAwait(false);
            AppLogger.Info($"[{Context.StationName}] 运行结束 {delayMs}ms 后已自动执行零漂校正", "ServoPress", category: LogCategory.Test);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // 离开完成态/停机属正常取消
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[{Context.StationName}] 运行结束后自动零漂校正失败：{ex.Message}", "ServoPress", category: LogCategory.Test);
        }
    }
}
