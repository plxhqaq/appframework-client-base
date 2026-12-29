// ============================================================================
//  文件：ServoPressPlcAddresses.cs
//  说明：信捷 HPF 伺服压机寄存器地址常量（Modbus 保持寄存器，十进制/十六进制见参数表）。
//        本文件只保留“运行/命令/步序/表结构”所需常量；全部可设置参数的地址由
//        ServoPressRegisterCatalog（ServoPressRegisterMap.cs + Generated）统一维护。
//        坐标口径：U5 监控区 0x1500(5376) 起；步序基址 36864，每步 50 寄存器。
// ============================================================================

namespace AppFramework.Module.ServoPress.Addressing;

/// <summary>压机 Modbus 寄存器地址常量与计算（单站，不做偏移）。</summary>
public static class ServoPressPlcAddresses
{
    // ---- 运行监控区（U5，只读；地址十进制） ----
    public const string ServoEnable = "5376";              // U5-00 使能状态
    public const string ServoState = "5377";               // U5-01 当前状态码
    public const string CurrentStep = "5378";              // U5-02 当前步序
    public const string CurrentTriggerWindow = "5379";     // U5-03 当前触发检测窗口号
    public const string FaultCode = "5380";                // U5-04 当前 NG/故障码（旧名保留）
    public const string NgCode = "5380";
    public const string CurrentPosition = "5381";          // U5-05/06 int32 0.01mm
    public const string CurrentPressure = "5383";          // U5-07/08 int32 kg
    public const string RealTimeVoltage = "5385";          // U5-09 int16 mV
    public const string CurrentSpeed = "5386";             // U5-10 int16 0.1mm/s
    public const string InflectionPosition = "5387";       // U5-11/12 int32 0.01mm
    public const string InflectionPressure = "5389";       // U5-13/14 int32 kg
    public const string DigitalInput = "5391";             // U5-15 原始输入端口位
    public const string DigitalOutput = "5392";            // U5-16 原始输出端口位
    public const string FunctionInput = "5393";            // U5-17 输入功能状态位
    public const string OutputFunctionPortState = "5394";  // U5-18 输出功能端口状态位
    public const string OutputFunctionState = "5395";      // U5-19 输出功能信号状态位
    public const string EndPosition = "5396";              // U5-20/21 本次结束位置 int32 0.01mm
    public const string EndPressure = "5398";              // U5-22/23 本次结束压力 int32 kg
    public const string MaxPosition = "5400";              // U5-24/25 本次最大位置 int32 0.01mm
    public const string MaxPressure = "5402";              // U5-26/27 本次峰值压力 int32 kg
    public const string PeakTorque = "5404";               // U5-28 峰值转矩 int16 %
    public const string TaskTimeStart = "5405";            // U5-29..32 h/min/s/ms
    public const string StepEndPosition = "5409";          // U5-33/34
    public const string StepEndPressure = "5411";          // U5-35/36
    public const string StepMaxPosition = "5413";          // U5-37/38
    public const string StepMaxPressure = "5415";          // U5-39/40
    public const string StepPeakTorque = "5417";           // U5-41
    public const string StepTimeStart = "5418";            // U5-42..45
    public const string StepRemainTimeStart = "5422";      // U5-46..49
    public const string CurveAcquisitionSignal = "5426";   // U5-50 曲线采集信号
    public const string HistoryFaultCode = "5427";         // U5-51..60 历史故障码 1..10
    public const string StepCompleteBitmap = "5437";       // U5-61..64 步序完成位图 0..63
    public const string SoftwareEnableState = "5441";      // U5-65 软件使能状态
    public const string CurveAcquisitionDownSignal = "5442"; // U5-66 仅下压曲线信号
    public const string UncalibratedPressure = "5446";     // U5-70/71 未校正压力 int32
    public const string RasterRulerPulse = "5466";         // U5-90..93 int64 外部光栅尺脉冲
    public const string EncoderPulse = "5470";             // U5-94..97 int64 编码器反馈脉冲

    // 监控/快照块起始与长度
    public const int SnapshotBlockStart = 0x1500;          // 5376
    public const int SnapshotBlockLength = 20;             // 0x1500..0x1513
    public const int CurveBlockStart = 0x1505;             // 5381 当前步/位置/压力/电压/速度
    public const int CurveBlockLength = 6;                 // 0x1505..0x150A
    public const int ResultBlockStart = 0x1514;            // 5396
    public const int ResultBlockLength = 47;               // 0x1514..0x1542
    public const int EnableStateRegister = 5376;           // U5-00
    public const int SoftwareEnableStateRegister = 5441;   // U5-65
    public const int RasterPulseRegister = 5466;           // U5-90..93 外部光栅尺脉冲 int64
    public const int RasterPulseLength = 4;
    public const int EnableModeRegister = 3;               // P0-03

    // ---- 命令/触发（F0/F1/F3/F4；均为 16 位寄存器） ----
    public const ushort AlarmClearCommand = 8192;          // F0-00 0x2000 清除报警
    public const ushort SoftwareEnableCommand = 8453;      // F1-05 0x2105 软件使能（写 1 使能 / 写 0 断开）
    public const ushort SoftwareDisableCommand = 8453;     // F1-05 写 0 断开软件使能
    public const ushort RunTriggerSoftware = 8960;         // F3-00 0x2300 运行触发
    public const ushort StepJumpSoftware = 8961;           // F3-01
    public const ushort PauseSoftware = 8962;              // F3-02
    public const ushort EmergencyStopSoftware = 8963;      // F3-03
    public const ushort ResetToOriginSoftware = 8964;      // F3-04 复位回原
    public const ushort AutoManualSwitchSoftware = 8965;   // F3-05
    public const ushort JogPositiveSoftware = 8966;        // F3-06
    public const ushort JogNegativeSoftware = 8967;        // F3-07
    public const ushort OriginCalibrationSoftware = 8968;  // F3-08
    public const ushort ZeroDriftCorrectionSoftware = 8969; // F3-09
    public const int SingleStepTriggerBase = 9216;         // F4-00..F4-63 = 0x2400..0x243F

    // 旧命名别名（语义已纠正：均指向 F3 软件触发参数；不再使用 P5 配置地址当运行时信号）
    public const string AlarmClearSoftware = "8192";
    public const string SoftwareEnableWrite = "8453";
    public const string ResetToOriginSoftwareAddress = "8964";
    public const string AutoManualSwitchSoftwareAddress = "8965";
    public const string JogPositiveSoftwareAddress = "8966";
    public const string JogNegativeSoftwareAddress = "8967";
    public const string OriginCalibrationSoftwareAddress = "8968";
    public const string ZeroDriftCorrectionSoftwareAddress = "8969";

    public const string RunTriggerSoftwareAddress = "8960";
    public const string StepJumpSoftwareAddress = "8961";
    public const string PauseSoftwareAddress = "8962";
    public const string EmergencyStopSoftwareAddress = "8963";

    // ---- 步序 H 区 ----
    public const int StepBase = 36864;
    public const int StepRegisterSpan = 50;
    public const int MaxSteps = 64;
    public const int StepWriteRegisterCount = ServoPressRegisterCatalog.StepWriteRegisterCount;

    /// <summary>步序基址（1..64；越界裁剪）。</summary>
    public static int StepBaseAddress(int stepSortNumber) =>
        StepBase + (Math.Clamp(stepSortNumber, 1, MaxSteps) - 1) * StepRegisterSpan;

    /// <summary>步序某偏移寄存器地址。</summary>
    public static int StepAddress(int stepSortNumber, int offset) => StepBaseAddress(stepSortNumber) + offset;

    /// <summary>F4 单步触发寄存器地址（1..64 → 9216..9279）。</summary>
    public static string SingleStepTrigger(int stepSortNumber) =>
        (SingleStepTriggerBase + Math.Clamp(stepSortNumber, 1, MaxSteps) - 1).ToString();

    // ---- 压力校正 G1（20 点 × 4 寄存器：设定 int32 低/高 + 实测 int32 低/高） ----
    public const string CalibrationEnable = "33024";       // G1-00
    public const int CalibrationPointBase = 33025;         // G1-01
    public const int CalibrationRegistersPerPoint = 4;
    public const int CalibrationPointCount = 20;

    public static int CalibrationAddress(int pointIndex, int fieldIndex) =>
        CalibrationPointBase + (pointIndex * CalibrationRegistersPerPoint) + fieldIndex;

    // ---- 位置补偿 PA（2560 开关 + 10 组 × 4 寄存器：阈值 int32 + 补偿值 int32） ----
    public const string CompensationEnable = "2560";       // PA-00
    public const int CompensationPointBase = 2561;         // PA-01
    public const int CompensationRegistersPerPoint = 4;
    public const int CompensationPointCount = 10;

    /// <summary>第 i 组压力阈值地址（i=1..10，起始低字）。</summary>
    public static int CompensationThresholdAddress(int oneBasedIndex) =>
        CompensationPointBase + (Math.Clamp(oneBasedIndex, 1, CompensationPointCount) - 1) * CompensationRegistersPerPoint;

    /// <summary>第 i 组位置补偿值地址（i=1..10，起始低字）。</summary>
    public static int CompensationValueAddress(int oneBasedIndex) =>
        CompensationThresholdAddress(oneBasedIndex) + 2;

    // ---- 物料检测 ----
    public const ushort MaterialInspectionAddress = 1371;  // P5-91 0x55B

    /// <summary>把整型寄存器地址转为字符串。</summary>
    public static string P5(int register) => register.ToString();
}
