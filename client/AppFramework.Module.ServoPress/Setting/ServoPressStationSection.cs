// ============================================================================
//  文件：ServoPressStationSection.cs
//  说明：伺服压机的设备级设置段（非步序参数全部在此）。
//        需求4 起本段随设备走：序列化进 ServoPressInstanceConfig.ParametersJson
//        （宿主只搬运字符串，不解析），由模块面板 ServoPressStationSettingsPanelViewModel
//        读写，参数下发器按此写 PLC。旧配置仍可从 StationHardwareConfig.ModuleSectionJson
//        读出（由 ServoPressHardwareMigration 一次性搬过来）。
//
//  存储分组（本段 6 个属性区，序列化键，不改名以兼容旧配置）：
//    1. 采样与单位；2. IO 参数；3. 系统参数（P0/P9/G0）；4. 传感器校正；5. 位置补偿；6. 触发与双 IO。
//
//  面板分组（需求7：ServoPressStationSettingsPanelView 按老程序语义重排页签，仅调整归属，属性区不变）：
//    · 采样与单位；· IO 参数；
//    · 机械与传感器：P0/P9/G0 运动参数 + 传感器安装/电压/丝杆导程/减速比 + 回原 + 全闭环光栅与滤波；
//    · 安全动作：软硬件限位 + 限位/光幕动作 + NG/光幕后动作 + 急停；
//    · 触发与双 IO：触发源(G0-02/RunTriggerSource) + 双 IO(G0-03) + F4 + 自动启动；
//    · 物料检测：MaterialInspectionEnabled/Threshold（从「位置补偿」抽出，回归 2581/2582 语义）；
//    · 传感器校正：CalibrationEnabled + 20 点 + 自动零漂校正（G0-78/79/80）。
//
//  边界：只放「设备安装/调试属性」，不随档案切换；步序（随产品走）在档案段。
// ============================================================================

using AppFramework.Core.Config.Model;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Setting;

/// <summary>
/// 伺服压机设备级设置（序列化为 <c>ServoPressInstanceConfig.ParametersJson</c>）。
/// 属性初始化器即出厂默认值，面板打开空参数时按此回退。
/// </summary>
public sealed class ServoPressStationSection
{
    /// <summary>新建出厂默认段（含补齐的校正/补偿点列表）</summary>
    public static ServoPressStationSection CreateDefault() => new();

    // ========================================================================
    // 1. 采样与单位
    // ========================================================================

    /// <summary>快档轮询间隔(ms)：状态/步序/压力/位置（RTU 串行瓶颈，默认 100）</summary>
    [ConfigRange(50, 2000, DecimalPlaces = 0, Increment = 10)]
    public int PollIntervalMs { get; set; } = 100;

    /// <summary>慢档轮询间隔(ms)：故障码/电压/速度/光栅脉冲/采集信号（默认 500）</summary>
    [ConfigRange(100, 5000, DecimalPlaces = 0, Increment = 50)]
    public int SlowPollIntervalMs { get; set; } = 500;

    /// <summary>压力显示/上传单位（与 <see cref="ServoPressureUnit"/> 一致，上传 unit 取此值）</summary>
    public ServoPressureUnit PressureUnit { get; set; } = ServoPressureUnit.N;

    /// <summary>位置显示小数位（PLC 定点 0.001mm）</summary>
    [ConfigRange(0, 6, DecimalPlaces = 0, Increment = 1)]
    public int PositionDecimals { get; set; } = 3;

    /// <summary>压力显示小数位</summary>
    [ConfigRange(0, 6, DecimalPlaces = 0, Increment = 1)]
    public int PressureDecimals { get; set; } = 1;

    /// <summary>单事务接收超时(ms)：与 PLC 插件侧 ReceiveTimeoutMs 对齐，超时按通讯异常处理</summary>
    [ConfigRange(100, 60000, DecimalPlaces = 0, Increment = 100)]
    public int ReceiveTimeoutMs { get; set; } = 5000;

    /// <summary>曲线原始点上限（超出丢弃最早的采样点并记 Warn）</summary>
    [ConfigRange(1000, 500000, DecimalPlaces = 0, Increment = 1000)]
    public int CurvePointLimit { get; set; } = 200000;

    // ========================================================================
    // 2. IO 参数（P5 组：输出信号与手动操作）
    // ========================================================================

    /// <summary>启动时自动伺服使能（写 1300 = 1）</summary>
    public bool EnableServoOnStart { get; set; } = true;

    /// <summary>下发起始自动清报警（写 8192 脉冲）</summary>
    public bool ClearAlarmOnStart { get; set; } = true;

    /// <summary>报警清除脉冲宽度(ms)：写 1 → 等待 → 写 0</summary>
    [ConfigRange(20, 2000, DecimalPlaces = 0, Increment = 10)]
    public int AlarmClearPulseMs { get; set; } = 100;

    /// <summary>动作完成信号（1380 / P5-100）采样使能：启用后作为完成条件之一</summary>
    public bool ActionCompleteSignalEnabled { get; set; } = true;

    /// <summary>OK/NG 信号（1381/1382 / P5-101/102）采样使能：启用后作为终止条件之一</summary>
    public bool OkNgSignalEnabled { get; set; } = true;

    /// <summary>输出信号有效电平（0 = 高电平有效，1 = 低电平有效）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int OutputSignalActiveLevel { get; set; }

    /// <summary>手动点动速度（写 32809 / G0-05 侧点动速度寄存器）</summary>
    [ConfigRange(1, 1000, DecimalPlaces = 0, Increment = 1)]
    public int JogSpeed { get; set; } = 50;

    /// <summary>点动速度寄存器（P5-70 侧 G0-05 = 32773；上位机下发点动速度到本地址）</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int JogSpeedRegister { get; set; } = 32773;

    /// <summary>脉冲型输出信号保持时间(ms)（P5-74）</summary>
    [ConfigRange(0, 60000, DecimalPlaces = 0, Increment = 10)]
    public int OutputPulseHoldMs { get; set; } = 200;

    /// <summary>结果保持时间(ms)（P5-76：OK/NG 信号在任务结束后保持时长）</summary>
    [ConfigRange(0, 60000, DecimalPlaces = 0, Increment = 10)]
    public int ResultSignalHoldMs { get; set; } = 500;

    /// <summary>光幕信号使能（P5-77：0 = 不启用，1 = 启用）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int LightCurtainEnable { get; set; } = 1;

    /// <summary>急停信号使能（P5-78：0 = 不启用，1 = 启用）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int EmergencyStopEnable { get; set; } = 1;

    /// <summary>压力超量程保护阈值（P5-79；0 = 不启用全局压力保护）</summary>
    [ConfigRange(0, 999999, DecimalPlaces = 0, Increment = 1)]
    public int GlobalPressureProtection { get; set; }

    /// <summary>输入信号去抖滤波次数（P5-97）</summary>
    [ConfigRange(0, 100, DecimalPlaces = 0, Increment = 1)]
    public int InputFilterCount { get; set; } = 2;

    /// <summary>输出信号自检使能（P5-98：上电自检输出脉冲）</summary>
    public bool OutputSelfCheckEnabled { get; set; }

    // ========================================================================
    // 3. 系统参数（P0 / P9 / G0 组）
    // ========================================================================

    /// <summary>P0-03（系统参数位，语义见参数表）</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int P0_03 { get; set; }

    /// <summary>P0-04</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int P0_04 { get; set; }

    /// <summary>P0-05</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int P0_05 { get; set; }

    /// <summary>P0-33</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int P0_33 { get; set; }

    /// <summary>P0-53</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int P0_53 { get; set; }

    /// <summary>P9-13（回原相关参数）</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int P9_13 { get; set; } = 1;

    /// <summary>G0-02（触发方式参数）</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int G0_02 { get; set; }

    /// <summary>G0-03（触发方式参数）</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int G0_03 { get; set; }

    /// <summary>G0-05（点动速度等运动参数）</summary>
    [ConfigRange(0, 65535, DecimalPlaces = 0, Increment = 1)]
    public int G0_05 { get; set; } = 50;

    /// <summary>传感器安装方向（G0-10：0 = 正装，1 = 反装）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int SensorInstallDirection { get; set; }

    /// <summary>丝杆导程（G0-11，0.001mm 定点）</summary>
    [ConfigRange(1, 999999, DecimalPlaces = 0, Increment = 1)]
    public int ScrewLead { get; set; } = 10000;

    /// <summary>电子齿轮比分子（G0-12）</summary>
    [ConfigRange(1, 65535, DecimalPlaces = 0, Increment = 1)]
    public int GearRatioNumerator { get; set; } = 1;

    /// <summary>传感器无载输出对应电压（G0-13，0.001V 定点）</summary>
    [ConfigRange(-32768, 32767, DecimalPlaces = 0, Increment = 1)]
    public int SensorNoLoadVoltage { get; set; }

    /// <summary>传感器额定压力输出对应电压（G0-14，0.001V 定点）</summary>
    [ConfigRange(-32768, 32767, DecimalPlaces = 0, Increment = 1)]
    public int SensorRatedVoltage { get; set; } = 10000;

    /// <summary>传感器额定压力（G0-15）</summary>
    [ConfigRange(1, 999999, DecimalPlaces = 0, Increment = 1)]
    public int SensorPressureRating { get; set; } = 1000;

    /// <summary>回原模式（G0-30）</summary>
    [ConfigRange(0, 10, DecimalPlaces = 0, Increment = 1)]
    public int ReturnToOriginMode { get; set; }

    /// <summary>回原速度（G0-32）</summary>
    [ConfigRange(1, 999999, DecimalPlaces = 0, Increment = 1)]
    public int ReturnToOriginSpeed { get; set; } = 100;

    /// <summary>回原加速时间（G0-33）</summary>
    [ConfigRange(0, 60000, DecimalPlaces = 0, Increment = 1)]
    public int ReturnToOriginAccelMs { get; set; } = 100;

    /// <summary>回原减速时间（G0-34）</summary>
    [ConfigRange(0, 60000, DecimalPlaces = 0, Increment = 1)]
    public int ReturnToOriginDecelMs { get; set; } = 100;

    /// <summary>软限位上限（G0-38，0.001mm 定点）</summary>
    [ConfigRange(-999999, 999999, DecimalPlaces = 0, Increment = 1)]
    public int SoftLimitUpper { get; set; } = 999999;

    /// <summary>软限位下限（G0-39，0.001mm 定点）</summary>
    [ConfigRange(-999999, 999999, DecimalPlaces = 0, Increment = 1)]
    public int SoftLimitLower { get; set; }

    /// <summary>上限位保护动作（G0-40：0 = 报警停机，1 = 反向退出）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int UpperLimitAction { get; set; }

    /// <summary>下限位保护动作（G0-41：0 = 报警停机，1 = 反向退出）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int LowerLimitAction { get; set; }

    /// <summary>光幕信号动作（G0-42：0 = 不启用，1 = 报警停机）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int LightCurtainAction { get; set; } = 1;

    /// <summary>光幕触发后任务动作（G0-50）</summary>
    public ServoTaskAfterGratingAction TaskAfterGratingAction { get; set; } = ServoTaskAfterGratingAction.GoToNgAction;

    /// <summary>NG 后动作（G0-51）</summary>
    public ServoAfterNgAction AfterNgAction { get; set; } = ServoAfterNgAction.ManuallyResetToOriginal;

    /// <summary>光幕触发后回原动作（G0-52）</summary>
    public ServoBackAfterGratingAction BackAfterGratingAction { get; set; } = ServoBackAfterGratingAction.DisableGratingAlarm;

    /// <summary>急停后动作（G0-53：0 = 停机待复位，1 = 自动回原）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int EmergencyStopAction { get; set; }

    /// <summary>全闭环使能（G0-70：0 = 半闭环，1 = 全闭环光栅尺）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int ClosedLoopEnable { get; set; }

    /// <summary>光栅分辨率（G0-71，0.001mm 定点）</summary>
    [ConfigRange(1, 999999, DecimalPlaces = 0, Increment = 1)]
    public int GratingResolution { get; set; } = 1000;

    /// <summary>光栅计数方向（G0-72：0 = 正向，1 = 反向）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int GratingDirection { get; set; }

    /// <summary>光栅与编码器偏差报警阈值（G0-73，0.001mm 定点）</summary>
    [ConfigRange(0, 999999, DecimalPlaces = 0, Increment = 1)]
    public int GratingDeviationThreshold { get; set; } = 1000;

    /// <summary>光栅滤波次数（G0-74）</summary>
    [ConfigRange(0, 100, DecimalPlaces = 0, Increment = 1)]
    public int GratingFilterCount { get; set; } = 4;

    /// <summary>光栅偏差保护动作（G0-75：0 = 报警停机，1 = 忽略）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int GratingDeviationAction { get; set; }

    /// <summary>压力滤波次数（G0-76）</summary>
    [ConfigRange(0, 100, DecimalPlaces = 0, Increment = 1)]
    public int PressureFilterCount { get; set; } = 4;

    /// <summary>位置滤波次数（G0-77）</summary>
    [ConfigRange(0, 100, DecimalPlaces = 0, Increment = 1)]
    public int PositionFilterCount { get; set; } = 4;

    /// <summary>零漂自动校正使能（G0-78：上电自动采集零漂）</summary>
    [ConfigRange(0, 1, DecimalPlaces = 0, Increment = 1)]
    public int ZeroDriftAutoCorrect { get; set; }

    /// <summary>零漂采样次数（G0-79）</summary>
    [ConfigRange(1, 1000, DecimalPlaces = 0, Increment = 1)]
    public int ZeroDriftSampleCount { get; set; } = 20;

    /// <summary>零漂允许漂移量（G0-80）</summary>
    [ConfigRange(0, 32767, DecimalPlaces = 0, Increment = 1)]
    public int ZeroDriftTolerance { get; set; } = 50;

    // ========================================================================
    // 4. 传感器校正（G1 区，20 点）
    // ========================================================================

    /// <summary>校正使能（G1-00）</summary>
    public bool CalibrationEnabled { get; set; }

    /// <summary>校正点（固定 20 点，欠补/多补由面板与下发器裁剪）</summary>
    public List<ServoPressCalibrationPoint> CalibrationPoints { get; set; } = CreateDefaultCalibrationPoints();

    // ========================================================================
    // 5. 位置补偿（2560 区，10 点）
    // ========================================================================

    /// <summary>位置补偿使能（2560）</summary>
    public bool CompensationEnabled { get; set; }

    /// <summary>补偿点（固定 10 点）</summary>
    public List<ServoPressCompensationPoint> CompensationPoints { get; set; } = CreateDefaultCompensationPoints();

    /// <summary>物料检测使能（2581）</summary>
    public bool MaterialInspectionEnabled { get; set; }

    /// <summary>物料检测压力阈值（判定无料/卡料的压力下限）</summary>
    [ConfigRange(0, 999999, DecimalPlaces = 0, Increment = 1)]
    public int MaterialInspectionThreshold { get; set; } = 10;

    // ========================================================================
    // 6. 触发与双 IO
    // ========================================================================

    /// <summary>启动触发源：默认 F3-00（软件触发 8960），可选 P5-80（面板输入 1360）</summary>
    public ServoRunTriggerSource RunTriggerSource { get; set; } = ServoRunTriggerSource.SoftwareF3;

    /// <summary>双 IO 触发使能（两路启动信号同时有效才启动时）</summary>
    public bool DoubleIoTriggerEnabled { get; set; }

    /// <summary>双 IO 触发时间窗(ms)：两路信号须在此窗口内同时有效</summary>
    [ConfigRange(50, 10000, DecimalPlaces = 0, Increment = 10)]
    public int DoubleIoTriggerTimeMs { get; set; } = 500;

    /// <summary>启用 F4 单步触发（写 9216..9279 单步执行，调试用）</summary>
    public bool UseF4Triggers { get; set; }

    /// <summary>条码校验通过后自动启动（false = 等外部启动信号）</summary>
    public bool AutoStartAfterScan { get; set; } = true;

    /// <summary>补齐校正点列表到固定 20 点（空/欠补/多补一律规整）</summary>
    public void NormalizeCalibrationPoints()
    {
        CalibrationPoints ??= [];
        while (CalibrationPoints.Count < ServoPressPlcAddresses.CalibrationPointCount)
        {
            CalibrationPoints.Add(new ServoPressCalibrationPoint());
        }

        if (CalibrationPoints.Count > ServoPressPlcAddresses.CalibrationPointCount)
        {
            CalibrationPoints.RemoveRange(
                ServoPressPlcAddresses.CalibrationPointCount,
                CalibrationPoints.Count - ServoPressPlcAddresses.CalibrationPointCount);
        }
    }

    /// <summary>补齐补偿点列表到固定 10 点</summary>
    public void NormalizeCompensationPoints()
    {
        CompensationPoints ??= [];
        while (CompensationPoints.Count < ServoPressPlcAddresses.CompensationPointCount)
        {
            CompensationPoints.Add(new ServoPressCompensationPoint());
        }

        if (CompensationPoints.Count > ServoPressPlcAddresses.CompensationPointCount)
        {
            CompensationPoints.RemoveRange(
                ServoPressPlcAddresses.CompensationPointCount,
                CompensationPoints.Count - ServoPressPlcAddresses.CompensationPointCount);
        }
    }

    /// <summary>生成 20 个空校正点（出厂默认：未启用校正）</summary>
    private static List<ServoPressCalibrationPoint> CreateDefaultCalibrationPoints()
    {
        List<ServoPressCalibrationPoint> points = [];
        for (int i = 0; i < ServoPressPlcAddresses.CalibrationPointCount; i++)
        {
            points.Add(new ServoPressCalibrationPoint());
        }

        return points;
    }

    /// <summary>生成 10 个空补偿点（出厂默认：未启用补偿）</summary>
    private static List<ServoPressCompensationPoint> CreateDefaultCompensationPoints()
    {
        List<ServoPressCompensationPoint> points = [];
        for (int i = 0; i < ServoPressPlcAddresses.CompensationPointCount; i++)
        {
            points.Add(new ServoPressCompensationPoint());
        }

        return points;
    }
}

/// <summary>启动触发源（正式启动走哪一路信号）</summary>
public enum ServoRunTriggerSource
{
    /// <summary>软件触发 F3-00（8960）</summary>
    SoftwareF3 = 0,

    /// <summary>面板输入 P5-80（1360）</summary>
    PanelP5 = 1,
}
