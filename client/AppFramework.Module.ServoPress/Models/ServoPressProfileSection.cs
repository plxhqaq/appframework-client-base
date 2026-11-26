// ============================================================================
//  文件：ServoPressProfileSection.cs
//  说明：伺服压机模块档案段（随档案走的部分）。
//        - Steps：步序列表（PLC H 区任务，最多 64 步），由档案自定义段编辑器维护；
//        - OverallTimeoutSeconds：整轮测试超时（步序全部走完的兜底上限）；
//        - SerialNumberPattern：条码校验正则（空 = 放行）。
//        非步序参数（IO/系统/校正/补偿/触发方式）属设备级设置，落在工位设置面板的
//        ModuleSectionJson（见 Setting/ServoPressStationSection），不随档案走。
// ============================================================================

using AppFramework.Core.Config.Model;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.ServoPress.Models;

/// <summary>
/// 伺服压机档案段：步序列表 + 整轮超时 + 条码规则。
/// <see cref="Steps"/> 上限由模型（<see cref="ServoPressStep.StepSortNumber"/> 裁剪）
/// 与编辑页（禁新增并提示）双重保证。
/// </summary>
public sealed class ServoPressProfileSection : IModuleProfileSection
{
    /// <summary>所属测试模块 ID（多态序列化判别器，须与档案 <c>ModuleId</c> 一致）</summary>
    public string ModuleId { get; set; } = ServoPressContext.ModuleIdValue;

    /// <summary>步序列表（按 <see cref="ServoPressStep.StepSortNumber"/> 升序执行）</summary>
    public List<ServoPressStep> Steps { get; set; } = [];

    /// <summary>整轮测试超时（秒）：从启动触发到全部步序完成的兜底上限</summary>
    [ConfigRange(30, 3600, DecimalPlaces = 0, Increment = 1)]
    public int OverallTimeoutSeconds { get; set; } = 300;

    /// <summary>有效步序快照：序号 &gt;= 1 且指令模式非「不启用」，按序号升序（参数下发与结果合成共用）</summary>
    public IReadOnlyList<ServoPressStep> ActiveSteps =>
        [.. Steps
            .Where(step => step.StepSortNumber >= 1)
            .OrderBy(step => step.StepSortNumber)];

    /// <summary>条码校验正则（空 = 放行；非法正则按不通过处理）</summary>
    public string SerialNumberPattern { get; set; } = string.Empty;
}
