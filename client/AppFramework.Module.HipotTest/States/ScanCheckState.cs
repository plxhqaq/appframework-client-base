// ============================================================================
//  文件：ScanCheckState.cs
//  说明：条码校验状态。扫码（挂起条码消费）与码规则校验统一在此完成：
//        条码清洗（去 \r\n、滤空/NoRead）→ 档案规则校验（正则，空规则放行）→
//        通过写 SerialNumber 并触发 ScanVerified 直接进测试（现场无 PLC，无等闸门）；
//        失败记错误信息并触发 ScanInvalid 回等待；超时（可配置，默认不限时）同失败路径。
//        镜像 TorqueTest SequenceCheckState 的校验骨架但按本模块裁剪：
//        无 PLC 标志回写、无等采集标志留守、无抢占领取联动。
// ============================================================================

using System.Text.RegularExpressions;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Module.Integration;

namespace AppFramework.Module.HipotTest.States;

/// <summary>
/// 条码校验状态。进入时清空上轮校验残留，驻留行为为轮询挂起条码
/// （扫码枪服务或 UI 手动输入写入工位上下文）：
/// <list type="bullet">
/// <item>校验通过 → 记录 <see cref="HipotTestContext.SerialNumber"/> 并触发
/// <see cref="HipotTestEvents.ScanVerified"/> 进测试（现场无 PLC，校验通过即自动）</item>
/// <item>校验失败 → 记录错误信息并触发 <see cref="HipotTestEvents.ScanInvalid"/> 回等待</item>
/// <item>超时（<see cref="HipotTestContext.ScanTimeoutMs"/>，0 = 不限时）→ 同失败路径</item>
/// </list>
/// 驻留轮询带取消令牌检查，与测试等待状态共用事件循环阻塞模型。
/// </summary>
public sealed class ScanCheckState : HipotTestStateBase
{
    /// <param name="context">工位上下文</param>
    public ScanCheckState(HipotTestContext context) : base(context)
    {
    }

    /// <inheritdoc />
    public override string Name => HipotTestStates.ScanCheck;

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
                            await Context.FireEventAsync(HipotTestEvents.ScanInvalid).ConfigureAwait(false);
                            return;
                        }

                        Context.SerialNumber = barcode;
                        await Context.FireEventAsync(HipotTestEvents.ScanVerified).ConfigureAwait(false);
                    }
                    else
                    {
                        Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_SequenceCheckFail"], Context.StationNumber, barcode);
                        await Context.FireEventAsync(HipotTestEvents.ScanInvalid).ConfigureAwait(false);
                    }

                    return;
                }

                // 空码/NoRead 视为未扫码，继续等待
            }

            // 超时保护（ScanTimeoutMs = 0 不限时，对应旧程序无限等待语义）
            if (DateTime.UtcNow > deadline)
            {
                Context.ErrorMessage = string.Format(LanguageManager.Instance["LOG_ScanTimeout"], Context.StationNumber, Context.ScanTimeoutMs);
                await Context.FireEventAsync(HipotTestEvents.ScanInvalid).ConfigureAwait(false);
                return;
            }

            await Task.Delay(Context.PollIntervalMs, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// 执行外部测试前校验（集成层）。未接入集成层（流水线为 null）时直接放行；
    /// 被拒绝时写入错误信息（触发居中弹窗）并返回 false。
    /// 本模块无 PLC，故无标志回写与留守闸门，拒绝即回等待。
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
    /// 按档案规则校验条码。规则来自模块档案段的 <see cref="Models.HipotTestProfileSection.SerialNumberPattern"/>：
    /// 无档案或空规则 = 通过；正则表达式匹配（<see cref="Regex.IsMatch(string, string)"/>）。
    /// 非法正则（配置错误）拒绝通过并记警告（fail-closed：宁可拦住不可漏放）。
    /// </summary>
    /// <param name="barcode">清洗后的条码</param>
    private bool Validate(string barcode)
    {
        string pattern = Context.RunSettings?.SerialNumberPattern ?? string.Empty;
        if (string.IsNullOrWhiteSpace(pattern))
        {
            // 无档案/空规则 = 通过（空规则放行）
            return true;
        }

        try
        {
            return Regex.IsMatch(barcode, pattern);
        }
        catch (ArgumentException ex)
        {
            AppLogger.Warn($"[{Context.StationName}] 档案条码规则非法正则，已按不通过处理：{ex.Message}", "HipotTest", category: LogCategory.Config);
            return false;
        }
    }
}
