// ============================================================================
//  文件：VirtualPositionProfileSection.cs
//  说明：虚位测试模块私有档案段（镜像 TorqueTestProfileSection 并叠加虚位专属字段）。
//        多态序列化以 ModuleId 作判别器（值 VirtualPositionContext.ModuleIdValue）。
//        字段对照旧程序 TestDetailParamsModel/TestParamsModel：
//        - 速度/角度/时间/减速比与扭力测试同义。
//        下降沿/拐点判定已全面转入数据链（AppFramework.Data.Processing 的 InflectionPointTool
//        /图节点参数）处理，本段不再承载测试类型/下降沿开关/疲劳循环等历史遗留项。
// ============================================================================

using AppFramework.Core.Config.Model;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.VirtualPosition.Models;

/// <summary>
/// 虚位测试模块档案段。
/// </summary>
public sealed class VirtualPositionProfileSection : IModuleProfileSection
{
    /// <summary>所属模块 ID（多态序列化判别器）</summary>
    public string ModuleId { get; set; } = VirtualPositionContext.ModuleIdValue;

    /// <summary>正向测试速度（设备一般 1~5rpm，默认取 1）</summary>
    [ConfigRange(0, double.MaxValue)]
    public double SpeedPos { get; set; } = 1;

    /// <summary>反向测试速度（设备一般 1~5rpm，默认取 1）</summary>
    [ConfigRange(0, double.MaxValue)]
    public double SpeedNeg { get; set; } = 1;

    /// <summary>正向空行程速度（设备一般 1~5rpm，默认取 1）</summary>
    [ConfigRange(0, double.MaxValue)]
    public double SpaceSpeedPos { get; set; } = 1;

    /// <summary>反向空行程速度（设备一般 1~5rpm，默认取 1）</summary>
    [ConfigRange(0, double.MaxValue)]
    public double SpaceSpeedNeg { get; set; } = 1;

    /// <summary>测试角度下限</summary>
    [ConfigRange(-360, 360)]
    public double AngleLow { get; set; } = 0;

    /// <summary>测试角度上限</summary>
    [ConfigRange(-360, 360)]
    public double AngleHigh { get; set; } = 170;

    /// <summary>回程暂停时间（秒）</summary>
    [ConfigRange(0, double.MaxValue)]
    public double BackPauseTime { get; set; } = 1.0;

    /// <summary>测试前等待时间（秒）</summary>
    [ConfigRange(0, double.MaxValue)]
    public double WaitTime { get; set; } = 1.0;

    /// <summary>空行程/变位次数</summary>
    [ConfigRange(0, 99, DecimalPlaces = 0, Increment = 1)]
    public int SpaceTimes { get; set; } = 1;

    /// <summary>是否启用扭矩上限保护</summary>
    public bool TorqueChecked { get; set; } = false;

    /// <summary>扭矩保护下限（与上限同属「低限 - 上限」区间，下限可为负）</summary>
    [ConfigRange(-99999, 99999)]
    public double TorqueLimitLow { get; set; } = 0;

    /// <summary>扭矩保护上限</summary>
    [ConfigRange(0, double.MaxValue)]
    public double TorqueLimitHigh { get; set; } = 100;

    /// <summary>扭矩保护上限百分比</summary>
    [ConfigRange(0, 2)]
    public double TorqueLimitPercentHigh { get; set; } = 0.9;

    /// <summary>扭矩保护下限百分比</summary>
    [ConfigRange(0, 2)]
    public double TorqueLimitPercentLow { get; set; } = 0.9;

    /// <summary>去程变位检测使能</summary>
    public bool PositionChangeEnableGo { get; set; } = false;

    /// <summary>去程变位检测扭矩阈值</summary>
    public double PositionChangeTorqueGo { get; set; } = 0;

    /// <summary>去程变位检测位置阈值</summary>
    public double PositionChangePositionGo { get; set; } = 0;

    /// <summary>去程变位理论位置</summary>
    public double PositionChangeXTheoryPositionGo { get; set; } = 0;

    /// <summary>去程变位反向使能</summary>
    public bool PositionChangeXReverseEnableGo { get; set; } = false;

    /// <summary>零点启测力检测使能</summary>
    public bool StartCheckEnableZero { get; set; } = false;

    /// <summary>零点启测力扭矩阈值</summary>
    public double StartCheckTorqueZero { get; set; } = 0;

    /// <summary>零点启测力角度阈值</summary>
    public double StartCheckAngleZero { get; set; } = 0;

    /// <summary>启测点检测使能</summary>
    public bool StartCheckEnableTestStart { get; set; } = false;

    /// <summary>启测点扭矩阈值</summary>
    public double StartCheckTorqueTestStart { get; set; } = 0;

    /// <summary>电机减速比分子</summary>
    [ConfigRange(1, 1000, DecimalPlaces = 0, Increment = 1)]
    public int ReductionRatioNumerator { get; set; } = 18;

    /// <summary>电机减速比分母</summary>
    [ConfigRange(1, 1000, DecimalPlaces = 0, Increment = 1)]
    public int ReductionRatioDenominator { get; set; } = 1;

    // ---- 采集设置（原档案通用段字段，字段与语义不变） ----

    /// <summary>角度分组间隔（度）；采集时按此间隔对 Y 分组取均值，&lt;=0 时不分组（逐点保留）</summary>
    [ConfigRange(0, 360)]
    public double DegInterval { get; set; } = 0.1;

    /// <summary>是否忽略原点数据（X=0 且 Y=0 的点）</summary>
    public bool IsIgnoreOrigin { get; set; } = true;

    /// <summary>是否忽略角度突变数据（|ΔX| 超过 AngleMutationInterval 的点）</summary>
    public bool IsIgnoreMutationAngle { get; set; } = false;

    /// <summary>角度突变判定间隔（度）</summary>
    [ConfigRange(0, 360)]
    public double AngleMutationInterval { get; set; } = 0.2;
}
