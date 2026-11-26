// ============================================================================
//  文件：SequenceCheckState.cs
//  说明：序列号校验状态。扫码（挂起条码消费）与码规则校验统一在此完成，
//        映射旧虚位程序 StateStop.BindSN + ScanUtils_DataReceived 校验段：
//        条码清洗（去 \r\n、滤空/NoRead）→ 档案规则校验（正则/通配符二选一，
//        空规则放行）→ 通过写 PLC 扫码标志 1 并留守等 PLC 采集标志 11 才进清零检查；
//        失败写 5 记录错误信息回等待；超时（可配置，默认不限时）同失败路径。
//        入口约束：清零检查（StartZeroCheck）只能由 PLC 发送 11 采集标志驱动进入，
//        上位机不得自行推进（故 BarcodeVerified 不在校验通过那一刻发出）。
// ============================================================================

using System.Text.RegularExpressions;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;

namespace AppFramework.Module.VirtualPosition.States;

/// <summary>
/// 序列号校验状态。进入时清空上轮校验残留，驻留行为为轮询挂起条码
/// （扫码枪服务或 UI 手动输入写入工位上下文）：
/// <list type="bullet">
/// <item>校验通过 → 记录 <see cref="VirtualPositionContext.SerialNumber"/>、写扫码标志 1，
/// 随后留守等 PLC 采集标志 11，见到 11 才触发 <see cref="VirtualPositionEvents.BarcodeVerified"/> 进清零检查</item>
/// <item>校验失败 → 记录错误信息、写扫码标志 5，触发
/// <see cref="VirtualPositionEvents.BarcodeInvalid"/> 回等待状态（旧程序失败留守待重扫）</item>
/// <item>超时（<see cref="VirtualPositionContext.ScanTimeoutMs"/>，0 = 不限时）→ 同失败路径</item>
/// </list>
/// 等 11 阶段不设超时（旧程序语义：机器未发起则一直等），仅由事件打断（清空/重置/重设序列号）退出；
/// PLC 离线静默重试，不报错不刷日志。
/// 轮询带取消令牌检查，与去程/回程状态共用事件循环阻塞模型。
/// </summary>
public sealed class SequenceCheckState : VirtualPositionStateBase
{
    /// <param name="context">工位上下文</param>
    public SequenceCheckState(VirtualPositionContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => VirtualPositionStates.SequenceCheck;

    /// <inheritdoc />
    public override Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        // 清空上轮校验结果；挂起条码不清（扫码枪/手动输入先写入再触发 Start 进入本状态，
        // 由驻留轮询消费；测试期间的残留由 Wait 进入时统一丢弃）
        Context.SerialNumber = null;
        Context.ErrorMessage = null;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public override async Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
    {
        DateTime deadline = Context.ScanTimeoutMs > 0
            ? DateTime.UtcNow.AddMilliseconds(Context.ScanTimeoutMs)
            : DateTime.MaxValue;

        while (!cancellationToken.IsCancellationRequested)
        {
            string? barcode = Context.TakePendingBarcode();
            if (barcode is not null)
            {
                // 条码清洗：去除扫码枪回车换行并去空白（对应旧 ScanUtils_DataReceived）
                barcode = barcode.Replace("\r", "").Replace("\n", "").Trim();
                if (barcode.Length > 0 && !barcode.Equals("NoRead", StringComparison.OrdinalIgnoreCase))
                {
                    if (Validate(barcode))
                    {
                        // 本地档案规则通过后追加外部准入校验（MES 过漏站等）：
                        // 未接入集成层时跳过；拒绝/异常/超时一律拦截（fail-closed）
                        if (!await PassExternalValidationAsync(barcode, cancellationToken).ConfigureAwait(false))
                        {
                            await HandleValidationFailureAsync(cancellationToken).ConfigureAwait(false);
                            await Context.FireEventAsync(VirtualPositionEvents.BarcodeInvalid).ConfigureAwait(false);
                            return;
                        }

                        Context.SerialNumber = barcode;
                        await TryWriteScanFlagAsync(1, cancellationToken).ConfigureAwait(false);
                        // 入口闸门：清零检查只能由 PLC 发送 11 采集标志驱动进入，上位机不得自行推进；
                        // 校验通过后在此留守，被事件打断则不触发任何转换
                        (bool plcStarted, string? rescan) = await WaitForPlcStartFlagAsync(cancellationToken)
                            .ConfigureAwait(false);
                        if (plcStarted)
                        {
                            await Context.FireEventAsync(VirtualPositionEvents.BarcodeVerified).ConfigureAwait(false);
                            return;
                        }

                        // 等 11 期间来了新码：交回主循环按新码重校验并覆盖序列号，本轮不转换
                        if (rescan is not null)
                        {
                            Context.SetPendingBarcode(rescan);
                            continue;
                        }

                        return;
                    }
                    else
                    {
                        Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_SequenceCheckFail"], Context.StationNumber, barcode);
                        await HandleValidationFailureAsync(cancellationToken).ConfigureAwait(false);
                        await Context.FireEventAsync(VirtualPositionEvents.BarcodeInvalid).ConfigureAwait(false);
                    }
                    return;
                }
                // 空码/NoRead 视为未扫码，继续等待
            }

            // 超时保护（ScanTimeoutMs = 0 不限时，对应旧程序无限等待语义）
            if (DateTime.UtcNow > deadline)
            {
                Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_ScanTimeout"], Context.StationNumber, Context.ScanTimeoutMs);
                await Context.FireEventAsync(VirtualPositionEvents.BarcodeInvalid).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 执行外部测试前校验（集成层）。未接入集成层（流水线为 null）时直接放行；
    /// 被拒绝时写入错误信息（触发居中弹窗）并返回 false。
    /// 校验期间状态机驻留在本状态、PLC 未被写入扫码标志，机构不会动作。
    /// </summary>
    /// <param name="barcode">清洗后的条码</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>true = 允许进入测试</returns>
    private async Task<bool> PassExternalValidationAsync(string barcode, CancellationToken cancellationToken)
    {
        if (Context.PreTestValidation is not { } pipeline)
        {
            return true;
        }

        PreTestValidationResult decision = await pipeline.ValidateAsync(
            new PreTestValidationRequest(
                $"{Context.StationNumber}#工位",
                Context.StationName,
                barcode),
            cancellationToken).ConfigureAwait(false);

        if (decision.IsPermitted)
        {
            return true;
        }

        Context.ErrorMessage = string.IsNullOrWhiteSpace(decision.ValidatorId)
            ? decision.Message
            : $"{decision.ValidatorId}: {decision.Message}";
        return false;
    }

    /// <summary>
    /// 按档案规则校验条码。规则来自档案（对应旧程序 ArchiveModels[n].CodeRule）：
    /// 无档案或空规则 = 通过；正则模式 <see cref="Regex.IsMatch"/>；
    /// 通配符模式等长匹配（<c>*</c> 为任意字符）。
    /// </summary>
    /// <param name="barcode">清洗后的条码</param>
    private bool Validate(string barcode)
    {
        string? rule = Context.Profile?.CodeRule;
        if (string.IsNullOrEmpty(rule))
        {
            // 无档案/空规则 = 通过（旧程序语义：空规则放行）
            return true;
        }

        return Context.Profile!.CodeRuleRegularExpressionEnable
            ? Regex.IsMatch(barcode, rule)
            : MatchesWildcardFilter(barcode, rule);
    }

    /// <summary>
    /// 通配符过滤器匹配，等价旧程序 NormalUtils.JudgeStringByFilter：
    /// 规则空 = 通过；长度必须相等；逐位比较，<c>*</c> 匹配任意字符。
    /// </summary>
    /// <param name="input">待校验条码</param>
    /// <param name="pattern">规则（<c>*</c> 为通配符）</param>
    internal static bool MatchesWildcardFilter(string input, string pattern)
    {
        if (string.IsNullOrEmpty(pattern))
        {
            return true;
        }

        if (input is null || input.Length != pattern.Length)
        {
            return false;
        }

        for (int i = 0; i < pattern.Length; i++)
        {
            if (pattern[i] != '*' && pattern[i] != input[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// 校验失败回写：抢占领取启动的本轮写采集标志 CollectFlag=5（令 PLC 停止流程，且因回退 Wait 不进清零检查故不会写 TestEndFlag=1）；
    /// 非抢占失败维持旧语义写扫码标志 ScanFlag=5。
    /// </summary>
    private async Task HandleValidationFailureAsync(CancellationToken cancellationToken)
    {
        if (Context.IsStartFromPreemptive)
        {
            try
            {
                await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.CollectFlagAddr, 5, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // PLC 离线/写失败降级：失败结论已定，不阻断回退待机
            }
            return;
        }

        await TryWriteScanFlagAsync(5, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// 留守等 PLC 采集标志 11（进清零检查的唯一入口条件，旧程序由 PLC 发起而非上位机推进）：
    /// <list type="bullet">
    /// <item>11 → PlcStarted=true，允许触发 <see cref="VirtualPositionEvents.BarcodeVerified"/> 进清零检查</item>
    /// <item>1 → PLC 已跳过清零窗口直接发起去程（对应旧 StateStop 的 1→去程），同样放行，
    /// 由清零检查状态首轮读到 1 立即转去程</item>
    /// <item>0 等其它值 → 机器尚未发起，继续留守；PLC 离线/读失败静默重试，不计时不报错</item>
    /// <item>留守期间到达的新条码 → 原样返回给调用点重新校验（否则本方法占住了驻留循环，
    /// “校验期新码覆盖旧码”会失效）</item>
    /// </list>
    /// 无超时保护（旧程序语义：机器未发起则一直等），仅由转换事件取消驻留任务而退出。
    /// </summary>
    /// <param name="cancellationToken">取消令牌（事件到达时由引擎取消驻留）</param>
    /// <returns>PlcStarted = PLC 已发起本周期，可进清零检查；RescanBarcode = 需重新校验的新条码；
    /// 两者均空/false = 被取消打断，不触发转换</returns>
    private async Task<(bool PlcStarted, string? RescanBarcode)> WaitForPlcStartFlagAsync(CancellationToken cancellationToken)
    {
        AppLogger.Debug($"[{Context.StationName}] 序列号校验通过，等待 PLC 采集标志(11) 发起清零检查", "VirtualPosition", category: LogCategory.Test);
        bool readFailuresLogged = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            // 新码优先：先取挂起条码再读寄存器，保证 PLC 离线时重扫码也能被即时接手
            string? rescan = Context.TakePendingBarcode();
            if (!string.IsNullOrWhiteSpace(rescan))
            {
                return (false, rescan);
            }

            ushort collectFlag;
            try
            {
                collectFlag = await Context.PlcClient
                    .ReadAsync<ushort>(Context.Addresses.CollectFlagAddr, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (PlcNotConnectedException)
            {
                // 离线静默重试：链路恢复后继续判定，不阻断校验结论与状态流转
                await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }
            catch (InvalidOperationException ex)
            {
                // 连接后的读失败：只记一次避免刷日志（仍留守等 11，无超时保护）
                if (!readFailuresLogged)
                {
                    readFailuresLogged = true;
                    AppLogger.Warn($"[{Context.StationName}] 等 11 期间采集标志读取失败，继续重试：{ex.Message}", "VirtualPosition", category: LogCategory.Test);
                }

                await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
                continue;
            }

            if (collectFlag == 11 || collectFlag == 1)
            {
                AppLogger.Debug($"[{Context.StationName}] 收到 PLC 采集标志 {collectFlag}，进入清零检查", "VirtualPosition", category: LogCategory.Test);
                return (true, null);
            }

            await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }

        // 被转换事件打断（清空/重置/重设序列号等）：不触发 BarcodeVerified
        return (false, null);
    }

    /// <summary>
    /// 尽力写 PLC 扫码标志（通过=1/失败=5，对应旧程序 ScanFlag）。
    /// PLC 离线时降级忽略：校验结果已定，通知失败不阻断状态流转。
    /// </summary>
    /// <param name="value">标志值（1=通过 5=失败）</param>
    /// <param name="cancellationToken">取消令牌</param>
    private async Task TryWriteScanFlagAsync(ushort value, CancellationToken cancellationToken)
    {
        try
        {
            await Context.PlcClient.WriteAsync<ushort>(Context.Addresses.ScanFlagAddr, value, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception)
        {
            // PLC 离线/写失败降级（旧程序仅在 IsConnect 时写入，语义一致）
        }
    }
}
