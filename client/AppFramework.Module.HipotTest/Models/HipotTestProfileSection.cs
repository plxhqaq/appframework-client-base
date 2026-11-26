using AppFramework.Core.Config.Model;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.HipotTest.Models;

/// <summary>
/// 绝缘耐压测试模块私有档案段。字段保持最小集：仪器测试参数（电压/电流上限/时间等）
/// 由仪表侧设置，不进档案；本段仅承载「条码规则」与「整体超时」两个上位机侧参数。
/// 多态序列化以 <see cref="ModuleId"/> 作判别器（值 <see cref="HipotTestContext.ModuleIdValue"/>）。
/// </summary>
public sealed class HipotTestProfileSection : IModuleProfileSection
{
    /// <summary>所属模块 ID（多态序列化判别器）</summary>
    public string ModuleId { get; set; } = HipotTestContext.ModuleIdValue;

    /// <summary>
    /// 序列号校验规则（正则，<see cref="System.Text.RegularExpressions.Regex"/> 语法）。
    /// 空 = 不校验（仅要求非空条码）。
    /// </summary>
    public string SerialNumberPattern { get; set; } = string.Empty;

    /// <summary>
    /// 单轮测试整体超时上限（秒；默认 600 = 适配两步各 60s + 上升/稳定余量的 2-3 分钟流程）。
    /// 超时未收满两步结果时，按已收数据合成、缺失步骤判 NG（由结果合成器落地）。
    /// </summary>
    [ConfigRange(30, 7200, DecimalPlaces = 0, Increment = 1)]
    public int OverallTimeoutSeconds { get; set; } = 600;
}
