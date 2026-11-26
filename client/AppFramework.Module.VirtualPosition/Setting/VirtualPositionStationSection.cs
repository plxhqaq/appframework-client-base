// ============================================================================
//  文件：VirtualPositionStationSection.cs
//  说明：需求4（工位设置下沉模块）——虚位测试模块的工位专属设置段。
//        本段序列化进 StationHardwareConfig.ModuleSectionJson（宿主不解析、原样保存），
//        由模块面板 VirtualPositionStationSettingsPanelViewModel 读写。
//
//  边界：只放「模块私有、跨工位可不同」的参数；采集器/通道/PLC/图表外观等通用硬件
//        绑定仍由宿主 IStationHardwareBinding 直接落到工位配置的既有字段。
// ============================================================================

using AppFramework.Core.Config.Model;

namespace AppFramework.Module.VirtualPosition.Setting;

/// <summary>
/// 虚位测试工位专属设置（序列化为 <c>ModuleSectionJson</c>）。
/// 属性初始化器即出厂默认值，面板打开空段时按此回退。
/// </summary>
public sealed class VirtualPositionStationSection
{
    /// <summary>位移显示/判定单位（仅影响界面与报表展示，不改变采集值）</summary>
    public string Unit { get; set; } = "mm";

    /// <summary>机械原点偏移：位移零点相对机械原点的补偿量（单位同 <see cref="Unit"/>）</summary>
    [ConfigRange(-1000, 1000, DecimalPlaces = 3, Increment = 0.01)]
    public double MechanicalOriginOffset { get; set; }

    /// <summary>公差上限（单位同 <see cref="Unit"/>）</summary>
    [ConfigRange(-1000, 1000, DecimalPlaces = 3, Increment = 0.01)]
    public double ToleranceUpper { get; set; } = 0.5;

    /// <summary>公差下限（单位同 <see cref="Unit"/>）</summary>
    [ConfigRange(-1000, 1000, DecimalPlaces = 3, Increment = 0.01)]
    public double ToleranceLower { get; set; } = -0.5;
}
