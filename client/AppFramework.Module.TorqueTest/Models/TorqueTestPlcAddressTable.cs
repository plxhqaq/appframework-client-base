// ============================================================================
//  文件：TorqueTestPlcAddressTable.cs
//  说明：扭力测试模块 PLC 地址权限声明（模块代码内固定属性，不进档案、不走用户权限）。
//        权限位以状态机/设备调试页的实测用法为准：
//        - 只读：当前位置、L 区报警位（仅监视，无写入方）；
//        - 只写：参数下发与零点设置（无读取方）；
//        - 读写：握手/状态交互标志（状态机既轮询又置位）与模式/屏蔽切换（读当前值取反写回）。
//        表外地址经 PlcAccessGuard 默认放行，保证旧现场行为等价。
// ============================================================================

using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.TorqueTest.Models;

/// <summary>
/// 扭力测试模块地址表声明：按工位偏移生成 <see cref="IPlcAddressTable"/>，
/// 地址与 <see cref="TorqueTestPlcAddresses.CreateForStation"/> 保持一致。
/// </summary>
public static class TorqueTestPlcAddressTable
{
    /// <summary>
    /// 按工位号生成该工位的地址权限表（与默认地址偏移规则一致；
    /// 若现场经 TorqueTestPlcAddresses 属性覆盖过地址，需在工厂 CreateStationContext 与 CreateMachine 之间直接改写该上下文的地址表）。
    /// </summary>
    /// <param name="stationNumber">工位号（从 1 开始）</param>
    public static IPlcAddressTable Create(int stationNumber)
    {
        TorqueTestPlcAddresses a = TorqueTestPlcAddresses.CreateForStation(stationNumber);

        // 地址功能描述为资源键（ADDR_*），由 UI 层经 LanguageManager 解析展示（G2-7b）
        return new PlcAddressTable(
        [
            // ---- 参数下发（只写） ----
            new HardwareAddressPoint(nameof(a.TestBackPauseTimeAddr), a.TestBackPauseTimeAddr, AddressAccess.Write, AddressKind.Float, "ADDR_TestBackPauseTime"),
            new HardwareAddressPoint(nameof(a.TestWaitTimeAddr), a.TestWaitTimeAddr, AddressAccess.Write, AddressKind.Float, "ADDR_TestWaitTime"),
            new HardwareAddressPoint(nameof(a.SpaceTimesAddr), a.SpaceTimesAddr, AddressAccess.Write, AddressKind.Int32, "ADDR_SpaceTimes"),
            new HardwareAddressPoint(nameof(a.TestStartPositionAddr), a.TestStartPositionAddr, AddressAccess.Write, AddressKind.Float, "ADDR_TestStartPosition"),
            new HardwareAddressPoint(nameof(a.TestEndPositionAddr), a.TestEndPositionAddr, AddressAccess.Write, AddressKind.Float, "ADDR_TestEndPosition"),
            new HardwareAddressPoint(nameof(a.PositionChangeSetPositionAddr), a.PositionChangeSetPositionAddr, AddressAccess.Write, AddressKind.Float, "ADDR_PositionChangeSetPosition"),
            new HardwareAddressPoint(nameof(a.ZeroPointSetAddr), a.ZeroPointSetAddr, AddressAccess.Write, AddressKind.Float, "ADDR_ZeroPointSet"),
            new HardwareAddressPoint(nameof(a.ManualSpeedAddr), a.ManualSpeedAddr, AddressAccess.Write, AddressKind.Float, "ADDR_ManualSpeed"),
            new HardwareAddressPoint(nameof(a.TestReturnSpeedAddr), a.TestReturnSpeedAddr, AddressAccess.Write, AddressKind.Float, "ADDR_TestReturnSpeed"),
            new HardwareAddressPoint(nameof(a.TestGoSpeedAddr), a.TestGoSpeedAddr, AddressAccess.Write, AddressKind.Float, "ADDR_TestGoSpeed"),
            new HardwareAddressPoint(nameof(a.TestSpaceReturnSpeedAddr), a.TestSpaceReturnSpeedAddr, AddressAccess.Write, AddressKind.Float, "ADDR_TestSpaceReturnSpeed"),
            new HardwareAddressPoint(nameof(a.TestSpaceGoSpeedAddr), a.TestSpaceGoSpeedAddr, AddressAccess.Write, AddressKind.Float, "ADDR_TestSpaceGoSpeed"),

            // ---- 握手/状态交互标志（读写：状态机轮询并置位/清零） ----
            new HardwareAddressPoint(nameof(a.CollectFlagAddr), a.CollectFlagAddr, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_CollectFlag"),
            new HardwareAddressPoint(nameof(a.ScanFlagAddr), a.ScanFlagAddr, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_ScanFlag"),
            new HardwareAddressPoint(nameof(a.TestEndFlagAddr), a.TestEndFlagAddr, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_TestEndFlag"),
            new HardwareAddressPoint(nameof(a.PositionChangeFlagAddr), a.PositionChangeFlagAddr, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_PositionChangeFlag"),
            new HardwareAddressPoint(nameof(a.TestRunNegFlagAddr), a.TestRunNegFlagAddr, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_TestRunNegFlag"),

            // ---- 手动操作标志（读当前值取反写回 = 读写） ----
            new HardwareAddressPoint(nameof(a.AutoSwitchAddr), a.AutoSwitchAddr, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_AutoSwitch"),
            new HardwareAddressPoint(nameof(a.GratingShieldingAddr), a.GratingShieldingAddr, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_GratingShielding"),
            new HardwareAddressPoint(nameof(a.ScanShieldingAddr), a.ScanShieldingAddr, AddressAccess.ReadWrite, AddressKind.Int16, "ADDR_ScanShielding"),

            // ---- 命令位（只写） ----
            new HardwareAddressPoint(nameof(a.AxisResetAddr), a.AxisResetAddr, AddressAccess.Write, AddressKind.Int16, "ADDR_AxisReset"),
            new HardwareAddressPoint(nameof(a.FaultSilencingAddr), a.FaultSilencingAddr, AddressAccess.Write, AddressKind.Int16, "ADDR_FaultSilencing"),
            new HardwareAddressPoint(nameof(a.JogPosAddr), a.JogPosAddr, AddressAccess.Write, AddressKind.Int16, "ADDR_JogPos"),
            new HardwareAddressPoint(nameof(a.JogNegAddr), a.JogNegAddr, AddressAccess.Write, AddressKind.Int16, "ADDR_JogNeg"),

            // ---- 监视地址（只读） ----
            new HardwareAddressPoint(nameof(a.NowPositionAddr), a.NowPositionAddr, AddressAccess.Read, AddressKind.Float, "ADDR_NowPosition"),
            new HardwareAddressPoint(nameof(a.ServoAlarmAddr), a.ServoAlarmAddr, AddressAccess.Read, AddressKind.Bool, "ADDR_ServoAlarm"),
            new HardwareAddressPoint(nameof(a.GratingShieldingAlarmAddr), a.GratingShieldingAlarmAddr, AddressAccess.Read, AddressKind.Bool, "ADDR_GratingShieldingAlarm"),
            new HardwareAddressPoint(nameof(a.BackToOriginAlarmAddr), a.BackToOriginAlarmAddr, AddressAccess.Read, AddressKind.Bool, "ADDR_BackToOriginAlarm"),
            new HardwareAddressPoint(nameof(a.EmergencyStopAlarmAddr), a.EmergencyStopAlarmAddr, AddressAccess.Read, AddressKind.Bool, "ADDR_EmergencyStopAlarm"),
            new HardwareAddressPoint(nameof(a.MaterialNotRemovedAlarmAddr), a.MaterialNotRemovedAlarmAddr, AddressAccess.Read, AddressKind.Bool, "ADDR_MaterialNotRemovedAlarm"),
        ]);
    }
}
