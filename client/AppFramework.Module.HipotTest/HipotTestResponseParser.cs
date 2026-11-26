// ============================================================================
//  文件：HipotTestResponseParser.cs
//  说明：TH9110 测试结果响应解析器（纯函数，无状态）。
//        解析 FETCh 族结果的返回文本——协议格式（使用说明书 VER1.6 §5.2.7）：
//        「测试步骤:测试模式,实际测试电压（kV）,实际测量值,测试结论;」，
//        多步以分号分隔，如：
//        STEP 1:DC,4.382,0.000002,PASS;STEP 2:IR,2.502,1.486e+11,PASS;
//        兼容处理：步骤前缀（STEP/N 均可）、中英文分号、大小写、空白、缺失结论段。
//        测试中状态帧（FETCh:AUTO=ON 时 FETCh? 返回当前测试状态）：未完成步骤的
//        数值/结论字段为 "-----" 占位——数值解析为 null、结论非终态（HasFinalVerdict=false），
//        由等待逻辑（HipotResultTracker）据此继续等待。
//        单段解析失败静默跳过（不抛异常），由合成器按缺失/未完成步骤判 NG。
// ============================================================================

using System.Globalization;
using AppFramework.Module.HipotTest.Models;

namespace AppFramework.Module.HipotTest;

/// <summary>
/// TH9110 测试结果响应解析器。把一帧（或一条查询响应）文本拆分为
/// 各步 <see cref="HipotStepResult"/> 列表；数据单位保持协议原样（kV / A / Ω），
/// 单位换算由 <see cref="HipotTestResultComposer"/> 单点完成。
/// </summary>
public static class HipotTestResponseParser
{
    /// <summary>多步结果段分隔符（协议为 ASCII 分号；中文分号作容错）</summary>
    private static readonly char[] SegmentSeparators = [';', '；'];

    /// <summary>
    /// 解析响应文本为一组步骤结果（无有效段的文本返回空列表）。
    /// </summary>
    /// <param name="responseText">响应原文（可含多步、可含空白与结束符残留）</param>
    public static IReadOnlyList<HipotStepResult> Parse(string? responseText)
    {
        if (string.IsNullOrWhiteSpace(responseText))
        {
            return [];
        }

        List<HipotStepResult> results = [];
        foreach (string segment in responseText.Split(SegmentSeparators, StringSplitOptions.RemoveEmptyEntries))
        {
            if (TryParseSegment(segment, out HipotStepResult? result) && result is not null)
            {
                results.Add(result);
            }
        }

        return results;
    }

    /// <summary>
    /// 解析单个结果段（形如 <c>STEP 1:DC,4.382,0.000002,PASS</c>）。
    /// 字段最少 2 段（电压 + 测量值），数值可为 '-' 占位（测试中状态帧的未完成步骤，解析为 null）；
    /// 结论段可缺省（缺省视为不合格、非终态，安全方向）。
    /// </summary>
    /// <param name="segment">单段文本</param>
    /// <param name="result">解析产物（失败为 null）</param>
    internal static bool TryParseSegment(string segment, out HipotStepResult? result)
    {
        result = null;
        string text = segment.Trim();
        if (text.Length == 0)
        {
            return false;
        }

        // 「步骤:模式」与「字段列表」以首个冒号与随后首个逗号切分
        int colon = text.IndexOf(':');
        int comma = colon >= 0 ? text.IndexOf(',', colon + 1) : -1;
        if (colon <= 0 || comma < 0)
        {
            return false;
        }

        string stepPart = text[..colon];
        string mode = text[(colon + 1)..comma].Trim();

        // 步骤号：取步骤前缀中的数字（兼容 "STEP 1" / "Step1" / "1"）
        string digits = new(stepPart.Where(char.IsDigit).ToArray());
        if (digits.Length == 0 || mode.Length == 0
            || !int.TryParse(digits, NumberStyles.Integer, CultureInfo.InvariantCulture, out int stepNumber))
        {
            return false;
        }

        string[] fields = text[(comma + 1)..].Split(',');
        if (fields.Length < 2
            || !TryParseValueOrPlaceholder(fields[0], out double? voltageKv)
            || !TryParseValueOrPlaceholder(fields[1], out double? measured))
        {
            return false;
        }

        string verdict = fields.Length >= 3 ? fields[2].Trim() : string.Empty;
        result = new HipotStepResult
        {
            StepNumber = stepNumber,
            Mode = mode,
            VoltageKv = voltageKv,
            MeasuredValue = measured,
            Verdict = verdict,
            IsPass = IsPassVerdict(verdict),
        };
        return true;
    }

    /// <summary>步骤模式是否为直流耐压（DCW 家族；与绝缘电阻互斥判定）</summary>
    public static bool IsDcMode(string mode)
        => mode.Contains("DC", StringComparison.OrdinalIgnoreCase) && !IsIrMode(mode);

    /// <summary>步骤模式是否为绝缘电阻（IR 家族）</summary>
    public static bool IsIrMode(string mode)
        => mode.Contains("IR", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 结论文本判定：含 PASS 视为合格；其余（FAIL/大于上限/小于下限/ARC FAIL/GFI FAIL/空）一律不合格。
    /// 判定收窄为「明确 PASS 才通过」——宁可误判 NG，不可漏放不良品。
    /// </summary>
    internal static bool IsPassVerdict(string verdict)
        => verdict.Contains("PASS", StringComparison.OrdinalIgnoreCase);

    /// <summary>按不变文化解析数值（协议数值为科学计数法英文格式，如 1.486e+11）</summary>
    private static bool TryParseDouble(string text, out double value)
        => double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// 解析数值字段：可解析为 double → 值；纯 '-' 占位（测试中状态帧，如 "-----"）→ null；
    /// 两者皆非（乱码，如 notanumber）→ false（整段拒绝，静默跳过）。
    /// </summary>
    private static bool TryParseValueOrPlaceholder(string text, out double? value)
    {
        string trimmed = text.Trim();
        if (trimmed.Length > 0 && trimmed.All(c => c == '-'))
        {
            value = null;
            return true;
        }

        if (TryParseDouble(trimmed, out double parsed))
        {
            value = parsed;
            return true;
        }

        value = null;
        return false;
    }
}
