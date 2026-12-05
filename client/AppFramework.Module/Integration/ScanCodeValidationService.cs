// ============================================================================
//  文件：ScanCodeValidationService.cs
//  说明：扫码工步的公共校验段。把各模块状态里重复的「条码清洗 → 档案规则 →
//        外部准入校验（MES 过漏站/开工检查）→ 失败文案」收成一组无状态方法，
//        模块状态只保留自己的成功/失败动作（写 SN、PLC 标志、触发事件）。
//        语义与迁移前的各模块实现一致：空规则/空白规则放行，非法正则按
//        不通过处理（fail-closed），未接入集成层时外部校验直接放行。
// ============================================================================

using System.Text.RegularExpressions;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Module.Integration;

/// <summary>
/// 扫码校验共享服务：条码清洗、档案规则匹配、测试前校验调用与提示文案。
/// 不含状态机时序、PLC 写入或事件触发，这些仍由各模块状态负责。
/// </summary>
public static class ScanCodeValidationService
{
    /// <summary>扫码枪未读到码时返回的固定值（不区分大小写）。</summary>
    public const string NoReadBarcode = "NoRead";

    /// <summary>去除扫码枪附加的回车换行并裁剪空白（对应旧 ScanUtils_DataReceived）。</summary>
    public static string CleanBarcode(string barcode) =>
        barcode.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();

    /// <summary>清洗后的条码是否可用；空码与 NoRead 视为未扫码。</summary>
    public static bool IsUsableBarcode(string barcode) =>
        barcode.Length > 0 && !barcode.Equals(NoReadBarcode, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 按档案规则校验条码。规则为空或只有空白时放行；
    /// <paramref name="useRegex"/> 为 false 时按通配符规则（<c>*</c> 任意字符、等长匹配）。
    /// 正则非法（配置错误）拒绝通过并记警告，宁可拦住不可漏放。
    /// </summary>
    /// <param name="barcode">清洗后的条码</param>
    /// <param name="rule">档案规则；null/空/空白 = 放行</param>
    /// <param name="useRegex">true = 正则模式；false = 通配符模式</param>
    /// <param name="stationName">工位名称（日志用）</param>
    /// <param name="logSource">日志来源标识（模块名）</param>
    public static bool MatchesProfileRule(
        string barcode,
        string? rule,
        bool useRegex,
        string stationName,
        string logSource)
    {
        if (string.IsNullOrWhiteSpace(rule))
        {
            return true;
        }

        if (!useRegex)
        {
            return MatchesWildcardFilter(barcode, rule);
        }

        try
        {
            return Regex.IsMatch(barcode, rule);
        }
        catch (ArgumentException ex)
        {
            AppLogger.Warn(
                $"[{stationName}] 档案条码规则非法正则，已按不通过处理：{ex.Message}",
                logSource,
                category: LogCategory.Config);
            return false;
        }
    }

    /// <summary>
    /// 通配符过滤器匹配，等价旧程序 NormalUtils.JudgeStringByFilter：
    /// 规则空 = 通过；长度必须相等；逐位比较，<c>*</c> 匹配任意字符。
    /// </summary>
    public static bool MatchesWildcardFilter(string input, string pattern)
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

    /// <summary>档案规则不通过的统一提示（含工位号与条码）。</summary>
    public static string FormatProfileRuleFailure(int stationNumber, string barcode) =>
        string.Format(LanguageManager.Instance["LOG_SequenceCheckFail"], stationNumber, barcode);

    /// <summary>扫码超时的统一提示（含工位号与超时毫秒）。</summary>
    public static string FormatScanTimeout(int stationNumber, int scanTimeoutMs) =>
        string.Format(LanguageManager.Instance["LOG_ScanTimeout"], stationNumber, scanTimeoutMs);

    /// <summary>
    /// 调用测试前校验流水线（MES 过漏站、MES 开工检查等）。
    /// 未接入集成层时直接放行；拒绝/异常/超时由流水线按 fail-closed 归一为拒绝。
    /// </summary>
    /// <param name="barcode">清洗后的条码</param>
    /// <param name="stationNumber">工位号</param>
    /// <param name="stationName">工位名称</param>
    /// <param name="moduleId">测试模块标识；由模块上下文显式传入，不再让请求漏传</param>
    /// <param name="pipeline">校验流水线；null = 未接入集成层</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>null = 放行；非 null = 拒绝提示（可直接写入 ErrorMessage）</returns>
    public static async Task<string?> ValidateExternalAsync(
        string barcode,
        int stationNumber,
        string stationName,
        string? moduleId,
        PreTestValidationPipeline? pipeline,
        CancellationToken cancellationToken = default)
    {
        if (pipeline is null)
        {
            return null;
        }

        PreTestValidationRequest request = new(
            $"{stationNumber}#工位",
            stationName,
            barcode)
        {
            ModuleId = moduleId,
        };

        PreTestValidationResult decision = await pipeline
            .ValidateAsync(request, cancellationToken)
            .ConfigureAwait(false);

        if (decision.IsPermitted)
        {
            return null;
        }

        return string.IsNullOrWhiteSpace(decision.ValidatorId)
            ? decision.Message
            : $"{decision.ValidatorId}: {decision.Message}";
    }
}
