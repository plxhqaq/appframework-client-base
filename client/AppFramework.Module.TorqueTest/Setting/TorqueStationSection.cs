// ============================================================================
//  文件：TorqueStationSection.cs
//  说明：需求4（工位设置下沉模块）——扭力测试模块的工位专属设置段。
//        本段序列化进 StationHardwareConfig.ModuleSectionJson（宿主不解析、原样保存），
//        由模块面板 TorqueStationSettingsPanelViewModel 读写。
//
//  边界：只放「模块私有、跨工位可不同」的参数；采集器/通道/PLC/图表外观等通用硬件
//        绑定仍由宿主 IStationHardwareBinding 直接落到工位配置的既有字段。
// ============================================================================

using AppFramework.Core.Config.Model;

namespace AppFramework.Module.TorqueTest.Setting;

/// <summary>
/// 扭力测试工位专属设置（序列化为 <c>ModuleSectionJson</c>）。
/// 属性初始化器即出厂默认值，面板打开空段时按此回退。
/// </summary>
public sealed class TorqueStationSection
{
    /// <summary>扭矩显示/判定单位（仅影响界面与报表展示，不改变采集值）</summary>
    public string Unit { get; set; } = "N·m";

    /// <summary>测试前自动归零（启动零位检查步骤是否强制）</summary>
    public bool ZeroBeforeTest { get; set; } = true;

    /// <summary>判定上限（单位同 <see cref="Unit"/>）</summary>
    [ConfigRange(0, 1000, DecimalPlaces = 2, Increment = 0.1)]
    public double UpperLimit { get; set; } = 5.0;

    /// <summary>判定下限（单位同 <see cref="Unit"/>）</summary>
    [ConfigRange(0, 1000, DecimalPlaces = 2, Increment = 0.1)]
    public double LowerLimit { get; set; } = 0.1;
}
