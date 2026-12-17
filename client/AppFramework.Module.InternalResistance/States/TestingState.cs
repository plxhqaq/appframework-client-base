using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InternalResistance.Instrument;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Protocol;
using AppFramework.Module.InternalResistance.Testing;
using AppFramework.Module.Integration;

namespace AppFramework.Module.InternalResistance.States;

/// <summary>测试执行：按入队顺序串行跑完本侧/两侧，每侧独立落结果并回写 PLC。</summary>
public sealed class TestingState(InternalResistanceContext context) : InternalResistanceStateBase(context)
{
    /// <inheritdoc />
    public override string Name => InternalResistanceStates.Testing;

    /// <inheritdoc />
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            IReadOnlyList<string> sides = Context.TakePendingRuns();

            // 空队列（启动前未入队/条码缺失）：只报错并回待机，绝不当作一次测试跑
            if (sides.Count == 0)
            {
                Context.ReportError(Text("IR_Err_NoPendingRuns", "无可执行子站（待测队列为空）"));
                return;
            }

            Context.TestStartedAt = DateTime.Now;
            try
            {
                await RunSidesAsync(sides, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Context.TestFinishedAt = DateTime.Now;
            }
        }
        finally
        {
            // 清理不依赖另一个 FSM 事件，停机期间也必须完成有界 PLC 对账。
            await Context.ReconcilePlcAcknowledgementsAsync().ConfigureAwait(false);
            if (Context.Machine is not { Status: MachineStatus.Stopping })
            {
                await Context.FireEventAsync(InternalResistanceEvents.Reset, CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>校验通过后逐侧串行执行；停机取消时立即停止，不再进入下一侧。</summary>
    private async Task RunSidesAsync(IReadOnlyList<string> sides, CancellationToken cancellationToken)
    {
        // 启动前校验：档案段 + 工位段（子站窗口/地址块/通道限值）；不合法时逐侧回 NG，
        // 绝不带着错误配置触发仪器。
        InternalResistanceProfileSection runSettings = Context.ResolveRunSettings();
        List<SectionValidationError> validationErrors =
        [
            .. InternalResistanceSectionValidator.ValidateProfile(runSettings),
            .. InternalResistanceSectionValidator.ValidateStation(Context.StationSettings, runSettings)
        ];
        if (validationErrors.Count > 0)
        {
            string message = string.Join("; ", validationErrors.Select(e => string.Format(Text(e.Key, e.Key), e.Member)));
            foreach (string side in sides)
            {
                InternalResistanceSubStation? invalidSub = Context.StationSettings.SubStations
                    .FirstOrDefault(s => string.Equals(s.Name, side, StringComparison.Ordinal));
                if (invalidSub is not null)
                {
                    await CompleteFailureAsync(invalidSub, Context.GetBarcode(side), message, cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            return;
        }

        foreach (string side in sides)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            await RunSideAsync(side, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunSideAsync(string sideName, CancellationToken cancellationToken)
    {
        InternalResistanceSubStation? sub = Context.StationSettings.SubStations
            .FirstOrDefault(s => s.Enabled && string.Equals(s.Name, sideName, StringComparison.Ordinal));
        if (sub is null)
        {
            return;
        }

        string barcode = Context.GetBarcode(sideName);
        Context.SerialNumber = barcode;
        if (Context.RetestLimitGate is { } retestLimitGate)
        {
            RetestLimitDecision limit = await retestLimitGate
                .EvaluateAsync(barcode, Context.ModuleId, cancellationToken)
                .ConfigureAwait(false);
            if (!limit.IsAllowed)
            {
                await CompleteFailureAsync(
                    sub,
                    barcode,
                    limit.Message ?? "已达重测限制",
                    cancellationToken,
                    ScanRejectKind.RetestLimit).ConfigureAwait(false);
                return;
            }
        }

        if (Context.PreTestValidation is { } pipeline)
        {
            PreTestValidationResult decision = await pipeline.ValidateAsync(
                new PreTestValidationRequest(
                    $"{Context.StationNumber}#工位",
                    Context.StationName,
                    barcode)
                {
                    ModuleId = Context.ModuleId
                },
                cancellationToken).ConfigureAwait(false);
            if (!decision.IsPermitted)
            {
                string message = string.IsNullOrWhiteSpace(decision.ValidatorId)
                    ? decision.Message ?? "开工检查未通过"
                    : $"{decision.ValidatorId}: {decision.Message}";
                await CompleteFailureAsync(sub, barcode, message, cancellationToken, ScanRejectKind.OnlineValidation).ConfigureAwait(false);
                return;
            }
        }

        IInstrumentDevice? instrument = Context.ResolveInstrument();
        if (instrument is null || instrument.State != HardwareConnectionState.Connected)
        {
            string error = string.Format(
                Text("IR_Err_InstrumentNotConnected", "仪器「{0}」未连接，无法测试"),
                instrument?.Name ?? "-");
            await CompleteFailureAsync(sub, barcode, error, cancellationToken).ConfigureAwait(false);
            return;
        }

        InternalResistanceSubStationRunOutcome outcome;
        InternalResistanceSubStationRunner runner = Context.Runner
            ?? throw new InvalidOperationException("InternalResistanceSubStationRunner 未注入：检查 AddInternalResistanceSystem 注册");
        try
        {
            outcome = await runner.RunAsync(
                sub,
                Context.ResolveRunSettings(),
                new InstrumentCommandAdapter(instrument),
                cancellationToken,
                instrument).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            await CompleteFailureAsync(sub, barcode, ex.Message, cancellationToken).ConfigureAwait(false);
            return;
        }

        InternalResistanceSubStationResult result = outcome.Result with { SerialNumber = barcode };
        await CompleteAsync(sub, result, outcome.Error, cancellationToken).ConfigureAwait(false);
    }

    private async Task CompleteFailureAsync(
        InternalResistanceSubStation sub,
        string barcode,
        string error,
        CancellationToken cancellationToken,
        ScanRejectKind? rejectKind = null)
    {
        if (rejectKind is { } kind)
        {
            AppLogger.Warn(
                $"[{Context.StationName}] 子站 {sub.Name} 开工校验未通过（{kind}）：{error}",
                "InternalResistance",
                category: LogCategory.Test);
        }

        List<InternalResistanceChannelReading> channels =
        [
            .. Context.ResolveRunSettings().Channels
                .Where(c => c.Enabled)
                .OrderBy(c => c.ChannelId)
                .Select(c =>
                {
                    (double? lower, double? upper) = c.GetDisplayLimits();
                    return new InternalResistanceChannelReading(c.ChannelId,
                        !string.IsNullOrWhiteSpace(c.DetectionPoint)
                            ? $"{c.ChannelId}({c.DetectionPoint.Trim()})"
                            : string.IsNullOrWhiteSpace(c.Label) ? $"CH{c.ChannelId}" : c.Label.Trim(),
                        0, lower, upper, false);
                })
        ];
        InternalResistanceSubStationResult result = new(
            sub.Name, barcode, DateTimeOffset.Now, DateTimeOffset.Now, channels, 0);
        await CompleteAsync(sub, result, error, cancellationToken, rejectKind).ConfigureAwait(false);
    }

    /// <summary>
    /// 回写 PLC（结果字 + 结果就绪应答）后再发布本侧结果；回写失败只报错不打断下一侧，
    /// 订阅者异常也不得吞掉本侧 PLC 结果（否则状态机回 Wait 后 PLC 永远等不到结果）。
    /// </summary>
    private async Task CompleteAsync(
        InternalResistanceSubStation sub,
        InternalResistanceSubStationResult result,
        string? error,
        CancellationToken cancellationToken,
        ScanRejectKind? rejectKind = null)
    {
        if (!string.IsNullOrWhiteSpace(error))
        {
            Context.ReportError(error);
        }

        var graph = InternalResistanceResultComposer.Compose(result);

        IPlcWordAccess? words = Context.ResolveWordAccess();
        if (words is not null && Context.HasPlcAcknowledgement(sub.Name))
        {
            InternalResistancePlcHandshake handshake = InternalResistancePlcHandshake.CreateForStation(words, Context.PlcStationNumber);
            try
            {
                await handshake.WriteResultAsync(
                    result.IsOk ? InternalResistanceAddressTable.ResultOk : InternalResistanceAddressTable.ResultNg,
                    cancellationToken).ConfigureAwait(false);
                Context.MarkPlcResultWritten(sub.Name);
                if (rejectKind is not null)
                {
                    await handshake.WriteValidationFailAsync(cancellationToken).ConfigureAwait(false);
                }
                await handshake.WriteAckAsync(InternalResistanceAddressTable.AckResultReady, cancellationToken).ConfigureAwait(false);
                Context.MarkResultWritten(sub.Name);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Context.ReportError(string.Format(
                    Text("IR_Err_PlcWriteFailed", "子站「{0}」结果回写 PLC 失败：{1}"),
                    sub.Name,
                    ex.Message));
            }
        }

        // 开工检查/重测限制拒绝不是一次测试：只回写 PLC NG 并弹窗报警，不合成结果、不落库、不上传。
        if (rejectKind is not null)
        {
            return;
        }

        Context.SetCurrentResult(graph);
        Context.PublishSubStationCompleted(new InternalResistanceSubStationCompletedEventArgs(
            result,
            graph,
            sub.Name,
            result.SerialNumber,
            result.StartedAt.LocalDateTime,
            result.FinishedAt.LocalDateTime));
    }

    /// <summary>
    /// 取资源文案；键缺失（Task 8 落表前）时回退同文案，避免索引器缺键防呆在早期运行期断言失败
    /// （与 Task 5 空条码文案同口径；Task 8 落键后以资源文案为准）。
    /// </summary>
    private static string Text(string key, string fallback) => LanguageManager.Instance.TryGet(key) ?? fallback;
}
