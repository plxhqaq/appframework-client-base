// ============================================================================
//  文件：ServoPressPlcAddresses.cs
//  说明：伺服压机 PLC 地址单一事实源（迁移自老程序 PLCUtils.InitAddress 与
//        《XINJE HPF 伺服压机参数表 250901》；老程序 D_OffSet = 0 不偏移）。
//        地址一律以整型寄存器号声明，读写时转字符串交给 HSL Modbus 客户端。
//
//  ============================ 参数对账表 ============================
//  （列：设置段属性 ↔ 参数号 ↔ 寄存器 ↔ 出厂默认；维护时同步四处：
//    本文件常量 → ServoPressStationSection 属性 → ServoPressParameterWriter 下发
//    → ServoPressStationSettingsPanelView.xaml 控件）
//
//  【上位机侧（无寄存器）】
//    PollIntervalMs / SlowPollIntervalMs / PressureUnit / PositionDecimals /
//    PressureDecimals / ReceiveTimeoutMs / CurvePointLimit
//
//  【1) 传感器/机械 G0-10..15】
//    SensorInstallDirection    G0-10  32778  int16  0
//    ScrewLead                 G0-11  32779  int16  10000 (0.001mm)
//    GearRatioNumerator        G0-12  32780  int16  1
//    SensorNoLoadVoltage       G0-13  32781  int16  0       (0.001V)
//    SensorRatedVoltage        G0-14  32782  int16  10000   (0.001V)
//    SensorPressureRating      G0-15  32783  int16  1000
//
//  【2) 限位/保护 G0-38..42】
//    SoftLimitUpper            G0-38  32806  int32  999999
//    SoftLimitLower            G0-39  32807  int32  0
//    UpperLimitAction          G0-40  32808  int16  0
//    LowerLimitAction          G0-41  32809  int16  0
//    LightCurtainAction        G0-42  32810  int16  1
//
//  【3) 回原 G0-30..34 + P9-13】
//    ReturnToOriginMode        G0-30  32798  int16  0
//    ReturnToOriginSpeed       G0-32  32800  int16  100
//    ReturnToOriginAccelMs     G0-33  32801  int16  100
//    ReturnToOriginDecelMs     G0-34  32802  int16  100
//    P9_13                     P9-13  2317   int16  1
//
//  【4) 光幕/NG 动作 G0-50..53】
//    TaskAfterGratingAction    G0-50  32825  int16  GoToNgAction
//    AfterNgAction             G0-51  32826  int16  ManuallyResetToOriginal
//    BackAfterGratingAction    G0-52  32828  int16  DisableGratingAlarm
//    EmergencyStopAction       G0-53  32827  int16  0
//
//  【5) 全闭环光栅 G0-70..80】
//    ClosedLoopEnable          G0-70  32838  int16  0
//    GratingResolution         G0-71  32839  int16  1000
//    GratingDirection          G0-72  32840  int16  0
//    GratingFilterCount        G0-74  32841  int16  4
//    GratingDeviationAction    G0-75  32842  int16  0
//    GratingDeviationThreshold G0-73  32843  int16  1000
//    PressureFilterCount       G0-76  32844  int16  4
//    PositionFilterCount       G0-77  32845  int16  4
//    ZeroDriftAutoCorrect      G0-78  32846  int16  0
//    ZeroDriftSampleCount      G0-79  32847  int16  20
//    ZeroDriftTolerance        G0-80  32848  int16  50
//
//  【6) 传感器校正 G1（20 点 × 4）】
//    CalibrationEnabled        G1-00  33024  int16  0
//    CalibrationPoints[i]      G1-01+ 33025  int16  全 0（每点 4 个：设定低/高、实测低/高）
//
//  【7) 位置补偿 2560 区（10 点 × 2）+ 物料检测】
//    CompensationEnabled       2560   2560   int16  0
//    CompensationPoints[i]     2561+  2561   int16  全 0（每点 2 个：压力阈值/位置系数）
//    MaterialInspectionEnabled 2581   2581   int16  0
//    MaterialInspectionThreshold—      2582   int32  10
//
//  【8) 触发/系统位】
//    G0_02 / G0_03 / G0_05            32770 / 32771 / 32773   int16  0 / 0 / 50
//    P0_03/04/05/33/53                3 / 4 / 5 / 33 / 53      int16  全 0
//    JogSpeed （下发到 JogSpeedRegister，默认 32773 = G0-05）
//
//  【9) 步序 H 区】基址 36864，每步 50 个寄存器，本程序写 29 个（偏移 0..46），
//    其余（偏移 3..7/18/19/21/25/27..35/48/49）由 PLC 程序自有语义，上位机不触碰。
//
//  【故意不下发的 P5 组映射】EnableServoOnStart / ClearAlarmOnStart / AlarmClearPulseMs /
//    ActionCompleteSignalEnabled / OkNgSignalEnabled / OutputSignalActiveLevel /
//    OutputPulseHoldMs / ResultSignalHoldMs / LightCurtainEnable / EmergencyStopEnable /
//    GlobalPressureProtection / InputFilterCount / OutputSelfCheckEnabled：
//    这些是 PLC 侧 IO 功能分配与时序参数（P5-74/76/77/78/79/97/98 等），由 PLC 程序与
//    触摸屏维护；上位机只读信号状态（1380/1381/1382）而不回写映射寄存器，
//    避免写坏现场接线语义（见 ServoPressParameterWriter 顶部说明）。
//
//  待现场对账项（需拿参数表 xlsx 逐行核，不在代码里盲猜寄存器）：
//    · P0 组现仅覆盖 03/04/05/33/53，全量清单待补；
//    · P5 组映射寄存器的确切地址未入代码（仅保留下发开关）；
//    · H 区字段偏移 3..7/18/19 等未使用位是否含必需参数；
//    · 故障码枚举覆盖度（见 ServoPressStepEnums.ToFaultDisplayText）。
// ====================================================================

using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Addressing;

/// <summary>
/// 伺服压机 PLC 地址常量与计算（单站，多工位按多 PLC 实例区分，不做偏移）。
/// </summary>
public static class ServoPressPlcAddresses
{
    // ---- 状态/结果读取（只读） ----

    /// <summary>压机使能状态（5376）</summary>
    public const string ServoEnable = "5376";

    /// <summary>伺服状态字（5377）</summary>
    public const string ServoState = "5377";

    /// <summary>当前步序号（5378）</summary>
    public const string CurrentStep = "5378";

    /// <summary>当前故障码（5380）</summary>
    public const string FaultCode = "5380";

    /// <summary>当前位置（5381，Int32）</summary>
    public const string CurrentPosition = "5381";

    /// <summary>当前压力（5383，Int32）</summary>
    public const string CurrentPressure = "5383";

    /// <summary>实时电压（5385，Int16 ×0.001）</summary>
    public const string RealTimeVoltage = "5385";

    /// <summary>当前速度（5386，Int16）</summary>
    public const string CurrentSpeed = "5386";

    /// <summary>数字输入位（5391）</summary>
    public const string DigitalInput = "5391";

    /// <summary>数字输出位（5392）</summary>
    public const string DigitalOutput = "5392";

    /// <summary>功能输入位（5393）</summary>
    public const string FunctionInput = "5393";

    /// <summary>终点压力对应位置（5396，Int32）</summary>
    public const string EndPressurePosition = "5396";

    /// <summary>终点压力（5398，Int32）</summary>
    public const string EndPressure = "5398";

    /// <summary>最大压力对应位置（5400，Int32）</summary>
    public const string MaxPressurePosition = "5400";

    /// <summary>最大压力（5402，Int32）</summary>
    public const string MaxPressure = "5402";

    /// <summary>曲线采集信号（5426）</summary>
    public const string CurveAcquisitionSignal = "5426";

    /// <summary>历史故障码（5427）</summary>
    public const string HistoryFaultCode = "5427";

    /// <summary>光栅尺脉冲（5466，Int64）</summary>
    public const string RasterRulerPulse = "5466";

    // ---- 手动操作/触发（读写） ----

    /// <summary>伺服使能（1300）</summary>
    public const string ServoEnableWrite = "1300";

    /// <summary>报警清除（1304，电平）</summary>
    public const string AlarmClearWrite = "1304";

    /// <summary>复位回原（1363）</summary>
    public const string ResetToOriginWrite = "1363";

    /// <summary>手/自动切换（1364）</summary>
    public const string AutoManualSwitchWrite = "1364";

    /// <summary>正向点动（1365）</summary>
    public const string JogPositiveWrite = "1365";

    /// <summary>反向点动（1366）</summary>
    public const string JogNegativeWrite = "1366";

    /// <summary>原点输入信号（1368）</summary>
    public const string OriginInputSignal = "1368";

    /// <summary>上限位信号（1369）</summary>
    public const string UpperLimitSignal = "1369";

    /// <summary>下限位信号（1370）</summary>
    public const string LowerLimitSignal = "1370";

    /// <summary>点动速度（G0-05 = 32773；与 <see cref="G0_05"/> 同址，保留语义别名）</summary>
    public const string JogSpeedWrite = "32773";

    /// <summary>软限位上限（G0-38 = 32806，0.001mm 定点）</summary>
    public const string SoftLimitUpper = "32806";

    /// <summary>软限位下限（G0-39 = 32807，0.001mm 定点）</summary>
    public const string SoftLimitLower = "32807";

    /// <summary>上限位保护动作（G0-40 = 32808）</summary>
    public const string UpperLimitAction = "32808";

    /// <summary>下限位保护动作（G0-41 = 32809）</summary>
    public const string LowerLimitAction = "32809";

    /// <summary>光幕信号动作（G0-42 = 32810）</summary>
    public const string LightCurtainAction = "32810";

    /// <summary>清除报警（软件触发，8192）</summary>
    public const string AlarmClearSoftware = "8192";

    /// <summary>软件使能（8453）</summary>
    public const string SoftwareEnable = "8453";

    // ---- 软件触发 / F3 组 ----

    /// <summary>启动运行触发（8960 = F3-00）</summary>
    public const string RunTriggerSoftware = "8960";

    /// <summary>步序跳转（8961）</summary>
    public const string StepJumpSoftware = "8961";

    /// <summary>暂停（8962）</summary>
    public const string PauseSoftware = "8962";

    /// <summary>急停（8963）</summary>
    public const string EmergencyStopSoftware = "8963";

    /// <summary>复位回原（8964）</summary>
    public const string ResetToOriginSoftware = "8964";

    /// <summary>手自动切换（8965）</summary>
    public const string AutoManualSwitchSoftware = "8965";

    /// <summary>正向点动（8966）</summary>
    public const string JogPositiveSoftware = "8966";

    /// <summary>反向点动（8967）</summary>
    public const string JogNegativeSoftware = "8967";

    /// <summary>原点标定（8968）</summary>
    public const string OriginCalibrationSoftware = "8968";

    /// <summary>零漂校正（8969）</summary>
    public const string ZeroDriftCorrectionSoftware = "8969";

    /// <summary>面板启动运行信号（P5-80 → 1360）</summary>
    public const string RunTriggerPanel = "1360";

    /// <summary>动作完成信号（P5-100 → 1380）</summary>
    public const string ActionCompleteSignal = "1380";

    /// <summary>测试 OK 信号（P5-101 → 1381）</summary>
    public const string ResultOkSignal = "1381";

    /// <summary>测试 NG 信号（P5-102 → 1382）</summary>
    public const string ResultNgSignal = "1382";

    /// <summary>单步触发基址（F4-00..F4-63 = 9216..9279，写 1 触发对应步）</summary>
    public const int SingleStepTriggerBase = 9216;

    // ---- 系统参数（P0 / P9 / G0） ----

    /// <summary>P0-03</summary>
    public const string P0_03 = "3";

    /// <summary>P0-04</summary>
    public const string P0_04 = "4";

    /// <summary>P0-05</summary>
    public const string P0_05 = "5";

    /// <summary>P0-33</summary>
    public const string P0_33 = "33";

    /// <summary>P0-53</summary>
    public const string P0_53 = "53";

    /// <summary>P9-13（回原相关）</summary>
    public const string P9_13 = "2317";

    /// <summary>G0-02（触发方式）</summary>
    public const string G0_02 = "32770";

    /// <summary>G0-03（触发方式）</summary>
    public const string G0_03 = "32771";

    /// <summary>G0-05</summary>
    public const string G0_05 = "32773";

    /// <summary>传感器安装方向/丝杆导程等 G0-10 起点</summary>
    public const int G0_10 = 32778;

    /// <summary>回原模式起点（32798 = G0-30）</summary>
    public const string ReturnToOriginMode = "32798";

    /// <summary>回原速度（32800 = G0-32）</summary>
    public const string ReturnToOriginSpeed = "32800";

    /// <summary>传感器无载输出对应电压（32781 = G0-13）</summary>
    public const string SensorNoLoadVoltage = "32781";

    /// <summary>传感器额定压力输出对应电压（32782 = G0-14）</summary>
    public const string SensorRatedVoltage = "32782";

    /// <summary>传感器额定压力（32783 = G0-15）</summary>
    public const string SensorPressureRating = "32783";

    /// <summary>全闭环使能（32838 = G0-70）</summary>
    public const string ClosedLoopEnable = "32838";

    /// <summary>光栅分辨率（32839 = G0-71）</summary>
    public const string GratingResolution = "32839";

    /// <summary>光栅计数方向（32840 = G0-72）</summary>
    public const string GratingDirection = "32840";

    /// <summary>偏差报警阈值（32843 = G0-75）</summary>
    public const string GratingDeviationThreshold = "32843";

    /// <summary>光幕触发后任务动作（32825）</summary>
    public const string TaskAfterGratingAction = "32825";

    /// <summary>NG 后动作（32826）</summary>
    public const string AfterNgAction = "32826";

    /// <summary>回原时控制动作（32828）</summary>
    public const string BackAfterGratingAction = "32828";

    // ---- 校正 G1 区 ----

    /// <summary>校正使能（G1-00 = 33024）</summary>
    public const string CalibrationEnable = "33024";

    /// <summary>校正点首寄存器（G1-01 = 33025；每点 4 个寄存器）</summary>
    public const int CalibrationPointBase = 33025;

    /// <summary>每个校正点占用的寄存器数（设定压力低/高、实测压力低/高）</summary>
    public const int CalibrationRegistersPerPoint = 4;

    /// <summary>校正点数量</summary>
    public const int CalibrationPointCount = 20;

    // ---- 位置补偿 ----

    /// <summary>位置补偿使能（2560）</summary>
    public const string CompensationEnable = "2560";

    /// <summary>补偿点首寄存器（2561；每点 2 个寄存器：压力阈值 + 位置系数）</summary>
    public const int CompensationPointBase = 2561;

    /// <summary>每个补偿点占用的寄存器数</summary>
    public const int CompensationRegistersPerPoint = 2;

    /// <summary>补偿点数量</summary>
    public const int CompensationPointCount = 10;

    /// <summary>物料检测使能（2581）</summary>
    public const string MaterialInspectionEnable = "2581";

    // ---- 步序 H 区 ----

    /// <summary>步序区基址（H0-00 = 36864）</summary>
    public const int StepBase = 36864;

    /// <summary>每个步序占用的寄存器数（参数表固定 50）</summary>
    public const int StepRegisterSpan = 50;

    /// <summary>单个步序写入的参数寄存器数（16 位与 32 位字段合计）</summary>
    public const int StepWriteRegisterCount = 29;

    /// <summary>按步序序号计算基址（1..64；越界按边界裁剪）</summary>
    public static int StepBaseAddress(int stepSortNumber) =>
        StepBase + (Math.Clamp(stepSortNumber, 1, ServoPressStep.MaxSteps) - 1) * StepRegisterSpan;

    /// <summary>按步序序号 + 字段偏移计算寄存器地址</summary>
    public static int StepAddress(int stepSortNumber, int offset) => StepBaseAddress(stepSortNumber) + offset;

    /// <summary>F4 单步触发地址（步序序号 1..64 → 9216..9279）</summary>
    public static string SingleStepTrigger(int stepSortNumber) =>
        (SingleStepTriggerBase + Math.Clamp(stepSortNumber, 1, ServoPressStep.MaxSteps) - 1).ToString();

    /// <summary>校正点某字段地址（fieldIndex 0..3）</summary>
    public static int CalibrationAddress(int pointIndex, int fieldIndex) =>
        CalibrationPointBase + (pointIndex * CalibrationRegistersPerPoint) + fieldIndex;

    /// <summary>补偿点某字段地址（fieldIndex 0..1）</summary>
    public static int CompensationAddress(int pointIndex, int fieldIndex) =>
        CompensationPointBase + (pointIndex * CompensationRegistersPerPoint) + fieldIndex;

    /// <summary>把 P5 组参数地址（IO 输出时序/使能条件）转为字符串</summary>
    public static string P5(int register) => register.ToString();
}
