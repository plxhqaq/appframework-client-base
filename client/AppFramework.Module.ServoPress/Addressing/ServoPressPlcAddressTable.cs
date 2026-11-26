// ============================================================================
//  文件：ServoPressPlcAddressTable.cs
//  说明：伺服压机模块 PLC 地址权限声明（模块代码内固定属性，不进档案、不走用户权限）。
//        权限位以状态机/设备调试页的实际用法为准：
//        - 只读：状态/结果/输入输出/光栅尺等监视地址（无写入方）；
//        - 只写：参数下发、手动命令与触发（无读取方，写后由状态字反馈）；
//        - 读写：需要读回校验的交互标志（手自动切换/脉冲复位类）；
//        步序 H 区与校正/补偿区按「每个步序/每个点」逐条生成，保证调试页与
//        参数下发器的每个写入点都在表内（表外地址经 PlcAccessGuard 默认放行）。
// ============================================================================

using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Addressing;

/// <summary>
/// 伺服压机模块地址表声明：生成 <see cref="IPlcAddressTable"/>，
/// 地址与 <see cref="ServoPressPlcAddresses"/> 保持单一事实源（老程序 D_OffSet = 0，单站不偏移）。
/// </summary>
public static class ServoPressPlcAddressTable
{
    /// <summary>步序字段定义：寄存器偏移 + 数据类型 + 功能描述资源键</summary>
    private static readonly (int Offset, AddressKind Kind, string DescKey)[] StepFields =
    [
        (0, AddressKind.Int16, "ADDR_ServoPressStepTrigger"),        // 触发条件
        (1, AddressKind.Int16, "ADDR_ServoPressStepMode"),          // 指令模式
        (2, AddressKind.Int16, "ADDR_ServoPressStepCompletion"),    // 完成条件
        (8, AddressKind.Int16, "ADDR_ServoPressStepOutputSignal"),  // 完成输出信号
        (9, AddressKind.Int16, "ADDR_ServoPressStepLightCurtain"),  // 光幕信号使能
        (10, AddressKind.Int16, "ADDR_ServoPressStepPosMode"),      // 位置模式
        (11, AddressKind.Int32, "ADDR_ServoPressStepTargetPos"),    // 目标位置（32 位）
        (15, AddressKind.Int16, "ADDR_ServoPressStepSpeed"),        // 速度限制
        (16, AddressKind.Int16, "ADDR_ServoPressStepAccel"),        // 加速时间
        (17, AddressKind.Int16, "ADDR_ServoPressStepDecel"),        // 减速时间
        (20, AddressKind.Int32, "ADDR_ServoPressStepTargetPress"),  // 目标压力（32 位）
        (22, AddressKind.Int16, "ADDR_ServoPressStepPidP"),         // PID 比例
        (23, AddressKind.Int16, "ADDR_ServoPressStepPidI"),         // PID 积分
        (24, AddressKind.Int16, "ADDR_ServoPressStepPidD"),         // PID 微分
        (26, AddressKind.Int16, "ADDR_ServoPressStepPidK"),         // PID 系数
        (36, AddressKind.Int16, "ADDR_ServoPressStepTimeH"),        // 时间-时
        (37, AddressKind.Int16, "ADDR_ServoPressStepTimeM"),        // 时间-分
        (38, AddressKind.Int16, "ADDR_ServoPressStepTimeS"),        // 时间-秒
        (39, AddressKind.Int16, "ADDR_ServoPressStepTimeMs"),       // 时间-毫秒
        (40, AddressKind.Int32, "ADDR_ServoPressStepPosMin"),       // 位置判定下限（32 位）
        (42, AddressKind.Int32, "ADDR_ServoPressStepPosMax"),       // 位置判定上限（32 位）
        (44, AddressKind.Int32, "ADDR_ServoPressStepPressMin"),     // 压力判定下限（32 位）
        (46, AddressKind.Int32, "ADDR_ServoPressStepPressMax"),     // 压力判定上限（32 位）
    ];

    /// <summary>
    /// 生成地址权限表（单站语义：stationNumber 仅作签名对齐，地址不偏移）。
    /// </summary>
    /// <param name="stationNumber">工位号（从 1 开始；老程序各工位地址相同，此处不做偏移）</param>
    public static IPlcAddressTable Create(int stationNumber)
    {
        List<HardwareAddressPoint> points =
        [
            // ---- 状态/结果监视（只读） ----
            Read(nameof(ServoPressPlcAddresses.ServoEnable), ServoPressPlcAddresses.ServoEnable, AddressKind.Int16, "ADDR_ServoPressEnableState"),
            Read(nameof(ServoPressPlcAddresses.ServoState), ServoPressPlcAddresses.ServoState, AddressKind.Int16, "ADDR_ServoPressState"),
            Read(nameof(ServoPressPlcAddresses.CurrentStep), ServoPressPlcAddresses.CurrentStep, AddressKind.Int16, "ADDR_ServoPressCurrentStep"),
            Read(nameof(ServoPressPlcAddresses.FaultCode), ServoPressPlcAddresses.FaultCode, AddressKind.Int16, "ADDR_ServoPressFaultCode"),
            Read(nameof(ServoPressPlcAddresses.CurrentPosition), ServoPressPlcAddresses.CurrentPosition, AddressKind.Int32, "ADDR_ServoPressPosition"),
            Read(nameof(ServoPressPlcAddresses.CurrentPressure), ServoPressPlcAddresses.CurrentPressure, AddressKind.Int32, "ADDR_ServoPressPressure"),
            Read(nameof(ServoPressPlcAddresses.RealTimeVoltage), ServoPressPlcAddresses.RealTimeVoltage, AddressKind.Int16, "ADDR_ServoPressVoltage"),
            Read(nameof(ServoPressPlcAddresses.CurrentSpeed), ServoPressPlcAddresses.CurrentSpeed, AddressKind.Int16, "ADDR_ServoPressSpeed"),
            Read(nameof(ServoPressPlcAddresses.DigitalInput), ServoPressPlcAddresses.DigitalInput, AddressKind.Int16, "ADDR_ServoPressDigitalInput"),
            Read(nameof(ServoPressPlcAddresses.DigitalOutput), ServoPressPlcAddresses.DigitalOutput, AddressKind.Int16, "ADDR_ServoPressDigitalOutput"),
            Read(nameof(ServoPressPlcAddresses.FunctionInput), ServoPressPlcAddresses.FunctionInput, AddressKind.Int16, "ADDR_ServoPressFunctionInput"),
            Read(nameof(ServoPressPlcAddresses.EndPressurePosition), ServoPressPlcAddresses.EndPressurePosition, AddressKind.Int32, "ADDR_ServoPressEndPressurePos"),
            Read(nameof(ServoPressPlcAddresses.EndPressure), ServoPressPlcAddresses.EndPressure, AddressKind.Int32, "ADDR_ServoPressEndPressure"),
            Read(nameof(ServoPressPlcAddresses.MaxPressurePosition), ServoPressPlcAddresses.MaxPressurePosition, AddressKind.Int32, "ADDR_ServoPressMaxPressurePos"),
            Read(nameof(ServoPressPlcAddresses.MaxPressure), ServoPressPlcAddresses.MaxPressure, AddressKind.Int32, "ADDR_ServoPressMaxPressure"),
            Read(nameof(ServoPressPlcAddresses.CurveAcquisitionSignal), ServoPressPlcAddresses.CurveAcquisitionSignal, AddressKind.Int16, "ADDR_ServoPressCurveSignal"),
            Read(nameof(ServoPressPlcAddresses.HistoryFaultCode), ServoPressPlcAddresses.HistoryFaultCode, AddressKind.Int16, "ADDR_ServoPressHistoryFault"),
            // 光栅尺脉冲为 64 位，DataKind 无 Int64，以 Double（64 位宽度）声明读取宽度
            Read(nameof(ServoPressPlcAddresses.RasterRulerPulse), ServoPressPlcAddresses.RasterRulerPulse, AddressKind.Double, "ADDR_ServoPressRasterPulse"),

            // ---- 结果信号（只读：OK/NG/动作完成由 PLC 置位） ----
            Read(nameof(ServoPressPlcAddresses.ActionCompleteSignal), ServoPressPlcAddresses.ActionCompleteSignal, AddressKind.Int16, "ADDR_ServoPressActionComplete"),
            Read(nameof(ServoPressPlcAddresses.ResultOkSignal), ServoPressPlcAddresses.ResultOkSignal, AddressKind.Int16, "ADDR_ServoPressResultOk"),
            Read(nameof(ServoPressPlcAddresses.ResultNgSignal), ServoPressPlcAddresses.ResultNgSignal, AddressKind.Int16, "ADDR_ServoPressResultNg"),

            // ---- 手动操作（读写：点动/复位/手自动切换需读回当前电平） ----
            Write(nameof(ServoPressPlcAddresses.ServoEnableWrite), ServoPressPlcAddresses.ServoEnableWrite, AddressKind.Int16, "ADDR_ServoPressEnableWrite"),
            Write(nameof(ServoPressPlcAddresses.AlarmClearWrite), ServoPressPlcAddresses.AlarmClearWrite, AddressKind.Int16, "ADDR_ServoPressAlarmClear"),
            Write(nameof(ServoPressPlcAddresses.ResetToOriginWrite), ServoPressPlcAddresses.ResetToOriginWrite, AddressKind.Int16, "ADDR_ServoPressResetOrigin"),
            ReadWrite(nameof(ServoPressPlcAddresses.AutoManualSwitchWrite), ServoPressPlcAddresses.AutoManualSwitchWrite, AddressKind.Int16, "ADDR_ServoPressAutoManual"),
            Write(nameof(ServoPressPlcAddresses.JogPositiveWrite), ServoPressPlcAddresses.JogPositiveWrite, AddressKind.Int16, "ADDR_ServoPressJogPos"),
            Write(nameof(ServoPressPlcAddresses.JogNegativeWrite), ServoPressPlcAddresses.JogNegativeWrite, AddressKind.Int16, "ADDR_ServoPressJogNeg"),
            Write(nameof(ServoPressPlcAddresses.JogSpeedWrite), ServoPressPlcAddresses.JogSpeedWrite, AddressKind.Int16, "ADDR_ServoPressJogSpeed"),
            Read(nameof(ServoPressPlcAddresses.OriginInputSignal), ServoPressPlcAddresses.OriginInputSignal, AddressKind.Int16, "ADDR_ServoPressOriginSignal"),
            Read(nameof(ServoPressPlcAddresses.UpperLimitSignal), ServoPressPlcAddresses.UpperLimitSignal, AddressKind.Int16, "ADDR_ServoPressUpperLimit"),
            Read(nameof(ServoPressPlcAddresses.LowerLimitSignal), ServoPressPlcAddresses.LowerLimitSignal, AddressKind.Int16, "ADDR_ServoPressLowerLimit"),
            Write(nameof(ServoPressPlcAddresses.AlarmClearSoftware), ServoPressPlcAddresses.AlarmClearSoftware, AddressKind.Int16, "ADDR_ServoPressAlarmClearSw"),
            Write(nameof(ServoPressPlcAddresses.SoftwareEnable), ServoPressPlcAddresses.SoftwareEnable, AddressKind.Int16, "ADDR_ServoPressSoftwareEnable"),

            // ---- 软件触发（F3 组，只写脉冲） ----
            Write(nameof(ServoPressPlcAddresses.RunTriggerSoftware), ServoPressPlcAddresses.RunTriggerSoftware, AddressKind.Int16, "ADDR_ServoPressRunTrigger"),
            Write(nameof(ServoPressPlcAddresses.StepJumpSoftware), ServoPressPlcAddresses.StepJumpSoftware, AddressKind.Int16, "ADDR_ServoPressStepJump"),
            Write(nameof(ServoPressPlcAddresses.PauseSoftware), ServoPressPlcAddresses.PauseSoftware, AddressKind.Int16, "ADDR_ServoPressPause"),
            Write(nameof(ServoPressPlcAddresses.EmergencyStopSoftware), ServoPressPlcAddresses.EmergencyStopSoftware, AddressKind.Int16, "ADDR_ServoPressEmergencyStop"),
            Write(nameof(ServoPressPlcAddresses.ResetToOriginSoftware), ServoPressPlcAddresses.ResetToOriginSoftware, AddressKind.Int16, "ADDR_ServoPressResetOriginSw"),
            Write(nameof(ServoPressPlcAddresses.AutoManualSwitchSoftware), ServoPressPlcAddresses.AutoManualSwitchSoftware, AddressKind.Int16, "ADDR_ServoPressAutoManualSw"),
            Write(nameof(ServoPressPlcAddresses.JogPositiveSoftware), ServoPressPlcAddresses.JogPositiveSoftware, AddressKind.Int16, "ADDR_ServoPressJogPosSw"),
            Write(nameof(ServoPressPlcAddresses.JogNegativeSoftware), ServoPressPlcAddresses.JogNegativeSoftware, AddressKind.Int16, "ADDR_ServoPressJogNegSw"),
            Write(nameof(ServoPressPlcAddresses.OriginCalibrationSoftware), ServoPressPlcAddresses.OriginCalibrationSoftware, AddressKind.Int16, "ADDR_ServoPressOriginCalibration"),
            Write(nameof(ServoPressPlcAddresses.ZeroDriftCorrectionSoftware), ServoPressPlcAddresses.ZeroDriftCorrectionSoftware, AddressKind.Int16, "ADDR_ServoPressZeroDrift"),
            Write(nameof(ServoPressPlcAddresses.RunTriggerPanel), ServoPressPlcAddresses.RunTriggerPanel, AddressKind.Int16, "ADDR_ServoPressRunTriggerPanel"),

            // ---- 系统参数（P0 / P9 / G0，写多读少 → 读写：面板可读回校验） ----
            ReadWrite(nameof(ServoPressPlcAddresses.P0_03), ServoPressPlcAddresses.P0_03, AddressKind.Int16, "ADDR_ServoPressP0_03"),
            ReadWrite(nameof(ServoPressPlcAddresses.P0_04), ServoPressPlcAddresses.P0_04, AddressKind.Int16, "ADDR_ServoPressP0_04"),
            ReadWrite(nameof(ServoPressPlcAddresses.P0_05), ServoPressPlcAddresses.P0_05, AddressKind.Int16, "ADDR_ServoPressP0_05"),
            ReadWrite(nameof(ServoPressPlcAddresses.P0_33), ServoPressPlcAddresses.P0_33, AddressKind.Int16, "ADDR_ServoPressP0_33"),
            ReadWrite(nameof(ServoPressPlcAddresses.P0_53), ServoPressPlcAddresses.P0_53, AddressKind.Int16, "ADDR_ServoPressP0_53"),
            ReadWrite(nameof(ServoPressPlcAddresses.P9_13), ServoPressPlcAddresses.P9_13, AddressKind.Int16, "ADDR_ServoPressP9_13"),
            ReadWrite(nameof(ServoPressPlcAddresses.G0_02), ServoPressPlcAddresses.G0_02, AddressKind.Int16, "ADDR_ServoPressG0_02"),
            ReadWrite(nameof(ServoPressPlcAddresses.G0_03), ServoPressPlcAddresses.G0_03, AddressKind.Int16, "ADDR_ServoPressG0_03"),
            ReadWrite(nameof(ServoPressPlcAddresses.G0_05), ServoPressPlcAddresses.G0_05, AddressKind.Int16, "ADDR_ServoPressG0_05"),
            ReadWrite(nameof(ServoPressPlcAddresses.ReturnToOriginMode), ServoPressPlcAddresses.ReturnToOriginMode, AddressKind.Int16, "ADDR_ServoPressOriginMode"),
            ReadWrite(nameof(ServoPressPlcAddresses.ReturnToOriginSpeed), ServoPressPlcAddresses.ReturnToOriginSpeed, AddressKind.Int16, "ADDR_ServoPressOriginSpeed"),
            ReadWrite(nameof(ServoPressPlcAddresses.SensorNoLoadVoltage), ServoPressPlcAddresses.SensorNoLoadVoltage, AddressKind.Int16, "ADDR_ServoPressSensorNoLoad"),
            ReadWrite(nameof(ServoPressPlcAddresses.SensorRatedVoltage), ServoPressPlcAddresses.SensorRatedVoltage, AddressKind.Int16, "ADDR_ServoPressSensorRatedVoltage"),
            ReadWrite(nameof(ServoPressPlcAddresses.SensorPressureRating), ServoPressPlcAddresses.SensorPressureRating, AddressKind.Int16, "ADDR_ServoPressSensorRating"),
            ReadWrite(nameof(ServoPressPlcAddresses.SoftLimitUpper), ServoPressPlcAddresses.SoftLimitUpper, AddressKind.Int32, "ADDR_ServoPressSoftLimitUpper"),
            ReadWrite(nameof(ServoPressPlcAddresses.SoftLimitLower), ServoPressPlcAddresses.SoftLimitLower, AddressKind.Int32, "ADDR_ServoPressSoftLimitLower"),
            ReadWrite(nameof(ServoPressPlcAddresses.UpperLimitAction), ServoPressPlcAddresses.UpperLimitAction, AddressKind.Int16, "ADDR_ServoPressUpperLimitAction"),
            ReadWrite(nameof(ServoPressPlcAddresses.LowerLimitAction), ServoPressPlcAddresses.LowerLimitAction, AddressKind.Int16, "ADDR_ServoPressLowerLimitAction"),
            ReadWrite(nameof(ServoPressPlcAddresses.LightCurtainAction), ServoPressPlcAddresses.LightCurtainAction, AddressKind.Int16, "ADDR_ServoPressLightCurtainAction"),
            ReadWrite(nameof(ServoPressPlcAddresses.ClosedLoopEnable), ServoPressPlcAddresses.ClosedLoopEnable, AddressKind.Int16, "ADDR_ServoPressClosedLoop"),
            ReadWrite(nameof(ServoPressPlcAddresses.GratingResolution), ServoPressPlcAddresses.GratingResolution, AddressKind.Int16, "ADDR_ServoPressGratingResolution"),
            ReadWrite(nameof(ServoPressPlcAddresses.GratingDirection), ServoPressPlcAddresses.GratingDirection, AddressKind.Int16, "ADDR_ServoPressGratingDirection"),
            ReadWrite(nameof(ServoPressPlcAddresses.GratingDeviationThreshold), ServoPressPlcAddresses.GratingDeviationThreshold, AddressKind.Int16, "ADDR_ServoPressGratingDeviation"),
            ReadWrite(nameof(ServoPressPlcAddresses.TaskAfterGratingAction), ServoPressPlcAddresses.TaskAfterGratingAction, AddressKind.Int16, "ADDR_ServoPressTaskAfterGrating"),
            ReadWrite(nameof(ServoPressPlcAddresses.AfterNgAction), ServoPressPlcAddresses.AfterNgAction, AddressKind.Int16, "ADDR_ServoPressAfterNg"),
            ReadWrite(nameof(ServoPressPlcAddresses.BackAfterGratingAction), ServoPressPlcAddresses.BackAfterGratingAction, AddressKind.Int16, "ADDR_ServoPressBackAfterGrating"),

            // ---- 校正 / 补偿（读写：面板可读回现场当前值） ----
            ReadWrite(nameof(ServoPressPlcAddresses.CalibrationEnable), ServoPressPlcAddresses.CalibrationEnable, AddressKind.Int16, "ADDR_ServoPressCalibrationEnable"),
            ReadWrite(nameof(ServoPressPlcAddresses.CompensationEnable), ServoPressPlcAddresses.CompensationEnable, AddressKind.Int16, "ADDR_ServoPressCompensationEnable"),
            ReadWrite(nameof(ServoPressPlcAddresses.MaterialInspectionEnable), ServoPressPlcAddresses.MaterialInspectionEnable, AddressKind.Int16, "ADDR_ServoPressMaterialInspection"),
        ];

        // ---- 校正点（20 点 × 4 寄存器）----
        for (int point = 0; point < ServoPressPlcAddresses.CalibrationPointCount; point++)
        {
            points.Add(ReadWrite(
                $"G1_{point:00}_SetLow",
                ServoPressPlcAddresses.CalibrationAddress(point, 0).ToString(),
                AddressKind.Int16,
                "ADDR_ServoPressCalibSetLow"));
            points.Add(ReadWrite(
                $"G1_{point:00}_SetHigh",
                ServoPressPlcAddresses.CalibrationAddress(point, 1).ToString(),
                AddressKind.Int16,
                "ADDR_ServoPressCalibSetHigh"));
            points.Add(ReadWrite(
                $"G1_{point:00}_ActualLow",
                ServoPressPlcAddresses.CalibrationAddress(point, 2).ToString(),
                AddressKind.Int16,
                "ADDR_ServoPressCalibActualLow"));
            points.Add(ReadWrite(
                $"G1_{point:00}_ActualHigh",
                ServoPressPlcAddresses.CalibrationAddress(point, 3).ToString(),
                AddressKind.Int16,
                "ADDR_ServoPressCalibActualHigh"));
        }

        // ---- 位置补偿点（10 点 × 2 寄存器）----
        for (int point = 0; point < ServoPressPlcAddresses.CompensationPointCount; point++)
        {
            points.Add(ReadWrite(
                $"Comp_{point:00}_Threshold",
                ServoPressPlcAddresses.CompensationAddress(point, 0).ToString(),
                AddressKind.Int16,
                "ADDR_ServoPressCompThreshold"));
            points.Add(ReadWrite(
                $"Comp_{point:00}_Coefficient",
                ServoPressPlcAddresses.CompensationAddress(point, 1).ToString(),
                AddressKind.Int16,
                "ADDR_ServoPressCompCoefficient"));
        }

        // ---- 步序 H 区（64 步 × 23 字段）----
        for (int step = 1; step <= ServoPressStep.MaxSteps; step++)
        {
            foreach ((int offset, AddressKind kind, string descKey) in StepFields)
            {
                points.Add(ReadWrite(
                    $"H{step:00}_{offset:00}",
                    ServoPressPlcAddresses.StepAddress(step, offset).ToString(),
                    kind,
                    descKey));
            }
        }

        // ---- F4 单步触发（64 步，只写脉冲）----
        for (int step = 1; step <= ServoPressStep.MaxSteps; step++)
        {
            points.Add(Write(
                $"F4_{step - 1:00}",
                ServoPressPlcAddresses.SingleStepTrigger(step),
                AddressKind.Int16,
                "ADDR_ServoPressSingleStepTrigger"));
        }

        return new PlcAddressTable(points);
    }

    /// <summary>只读地址点</summary>
    private static HardwareAddressPoint Read(string key, string address, AddressKind kind, string descKey) =>
        new(key, address, AddressAccess.Read, kind, descKey);

    /// <summary>只写地址点</summary>
    private static HardwareAddressPoint Write(string key, string address, AddressKind kind, string descKey) =>
        new(key, address, AddressAccess.Write, kind, descKey);

    /// <summary>读写地址点</summary>
    private static HardwareAddressPoint ReadWrite(string key, string address, AddressKind kind, string descKey) =>
        new(key, address, AddressAccess.ReadWrite, kind, descKey);
}
