namespace AppFramework.Module.HipotTest.Models;

/// <summary>
/// 仪表单步测试结果（由 <see cref="HipotTestResponseParser"/> 从响应文本解析产出）。
/// 协议依据：TH9110 使用说明书 VER1.6 第 5.2.7 节 FETCh 子系统 ——
/// 返回格式「测试步骤:测试模式,实际测试电压（kV）,实际测量值,测试结论;」，
/// 如 <c>STEP 1:DC,4.382,0.000002,PASS</c>。
/// 测试中状态帧（FETCh:AUTO=ON 时 FETCh? 返回当前测试状态）：未完成步骤的字段为
/// "-----" 占位——数值解析为 null，结论不具终态（<see cref="HasFinalVerdict"/> = false）。
/// 注：实际测量值按 SCPI 基单位返回——直流耐压步为电流（A），绝缘电阻步为电阻（Ω）；
/// 换算到界面/持久化单位（mA / GΩ）在 <see cref="HipotTestResultComposer"/> 单点完成。
/// </summary>
public sealed record HipotStepResult
{
    /// <summary>测试步骤号（仪表步进序号，从 1 开始）</summary>
    public int StepNumber { get; init; }

    /// <summary>测试模式原文（如 DC=直流耐压 / IR=绝缘电阻；未知模式原样保留）</summary>
    public string Mode { get; init; } = string.Empty;

    /// <summary>实际测试电压（kV，协议即基单位；null = 仪表以 '-' 占位，该步未完成）</summary>
    public double? VoltageKv { get; init; }

    /// <summary>实际测量值（原始基单位：直流耐压步=电流 A，绝缘电阻步=电阻 Ω；null = '-' 占位未完成）</summary>
    public double? MeasuredValue { get; init; }

    /// <summary>测试结论原文（如 PASS/FAIL/大于上限/ARC FAIL 等）</summary>
    public string Verdict { get; init; } = string.Empty;

    /// <summary>单项判定：结论含 PASS 视为合格（其余一律不合格，安全方向）</summary>
    public bool IsPass { get; init; }

    /// <summary>
    /// 结论是否为终结论：非空且非全 '-' 占位（空白容错）。
    /// 仪器测试中状态帧以 "-----" 标记未完成步骤——等待逻辑据此判定测试是否结束
    /// （仅 PASS/FAIL/超限文本等实际结论才算仪器给出的最终结果）。
    /// </summary>
    public bool HasFinalVerdict
    {
        get
        {
            foreach (char c in Verdict)
            {
                if (c != '-' && !char.IsWhiteSpace(c))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
