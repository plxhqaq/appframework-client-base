// ============================================================================
//  文件：HipotStationSection.cs
//  说明：需求4（工位设置下沉模块）——绝缘耐压模块的工位专属设置段。
//        本段序列化进 StationHardwareConfig.ModuleSectionJson（宿主不解析、原样保存），
//        由模块面板 HipotStationSettingsPanelViewModel 读写。
//
//  边界：只放「模块私有、跨工位可不同」的参数；仪器型号/通讯参数等全局硬件配置
//        仍由宿主的硬件设置页与采集器/仪器插件负责。
// ============================================================================

using AppFramework.Core.Config.Model;

namespace AppFramework.Module.HipotTest.Setting;

/// <summary>
/// 绝缘耐压工位专属设置（序列化为 <c>ModuleSectionJson</c>）。
/// 属性初始化器即出厂默认值，面板打开空段时按此回退。
/// </summary>
public sealed class HipotStationSection
{
    /// <summary>交流耐压模式（false = 直流；与仪表步骤模式的语义一致）</summary>
    public bool IsAcMode { get; set; }

    /// <summary>电压上限（kV）：超限由仪表侧最终拦截，此处用于上位机侧预校验与提示</summary>
    [ConfigRange(0.1, 20, DecimalPlaces = 2, Increment = 0.1)]
    public double VoltageLimitKv { get; set; } = 5.0;

    /// <summary>电流上限（mA）：同上</summary>
    [ConfigRange(0.1, 100, DecimalPlaces = 2, Increment = 0.1)]
    public double CurrentLimitMa { get; set; } = 10.0;

    /// <summary>升压时间（秒）：0 之外的最小 1 秒，避免仪表收到 0 时按瞬时升压处理</summary>
    [ConfigRange(1, 300, DecimalPlaces = 0, Increment = 1)]
    public int RampUpSeconds { get; set; } = 5;
}
