using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Module.RightWiperMotor.Models;

public static class RightWiperPlcAddressTable
{
    public static IPlcAddressTable Create(int stationNumber)
    {
        RightWiperPlcAddresses a = RightWiperPlcAddresses.CreateForStation(stationNumber);
        return new PlcAddressTable(
        [
            new HardwareAddressPoint(nameof(a.Start), a.Start, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_Start"),
            new HardwareAddressPoint(nameof(a.CylinderControl), a.CylinderControl, AddressAccess.Write, AddressKind.UInt16, "ADDR_RW_CylinderControl"),
            new HardwareAddressPoint(nameof(a.CylinderReady), a.CylinderReady, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_CylinderReady"),
            new HardwareAddressPoint(nameof(a.LoadControl), a.LoadControl, AddressAccess.Write, AddressKind.UInt16, "ADDR_RW_LoadControl"),
            new HardwareAddressPoint(nameof(a.LoadReady), a.LoadReady, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_LoadReady"),
            new HardwareAddressPoint(nameof(a.PhotoControl), a.PhotoControl, AddressAccess.Write, AddressKind.UInt16, "ADDR_RW_PhotoControl"),
            new HardwareAddressPoint(nameof(a.PhotoReady), a.PhotoReady, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_PhotoReady"),
            new HardwareAddressPoint(nameof(a.Alarm), a.Alarm, AddressAccess.Read, AddressKind.UInt16, "ADDR_RW_Alarm"),
            // 触发位需要回读：引擎靠读回确认残留 1 已复位，保证每次触发都有 0→1 上升沿。
            new HardwareAddressPoint(nameof(a.HeightTrigger), a.HeightTrigger, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_HeightTrigger"),
            // 测高结果在 PLC 侧是 32 位单精度浮点（占 2 个字），不能按双精度读 4 个字
            new HardwareAddressPoint(nameof(a.HeightValue), a.HeightValue, AddressAccess.Read, AddressKind.Float, "ADDR_RW_HeightValue"),
            new HardwareAddressPoint(nameof(a.HeightReady), a.HeightReady, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_HeightReady"),
            new HardwareAddressPoint(nameof(a.RotationalSpeed), a.RotationalSpeed, AddressAccess.Read, AddressKind.Float, "ADDR_RW_RotationalSpeed"),
        ]);
    }

    public static IPlcAddressTable CreateVision(int stationNumber)
    {
        RightWiperPlcAddresses a = RightWiperPlcAddresses.CreateForStation(stationNumber);
        return new PlcAddressTable(
        [
            new HardwareAddressPoint(nameof(a.Start), a.Start, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_Start"),
            new HardwareAddressPoint(nameof(a.CylinderControl), a.CylinderControl, AddressAccess.Write, AddressKind.UInt16, "ADDR_RW_CylinderControl"),
            new HardwareAddressPoint(nameof(a.CylinderReady), a.CylinderReady, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_CylinderReady"),
            new HardwareAddressPoint(nameof(a.LoadControl), a.LoadControl, AddressAccess.Write, AddressKind.UInt16, "ADDR_RW_LoadControl"),
            new HardwareAddressPoint(nameof(a.LoadReady), a.LoadReady, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_LoadReady"),
            new HardwareAddressPoint(nameof(a.PhotoControl), a.PhotoControl, AddressAccess.Write, AddressKind.UInt16, "ADDR_RW_PhotoControl"),
            new HardwareAddressPoint(nameof(a.PhotoReady), a.PhotoReady, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_PhotoReady"),
            new HardwareAddressPoint(nameof(a.Alarm), a.Alarm, AddressAccess.Read, AddressKind.UInt16, "ADDR_RW_Alarm"),
            // 触发位需要回读：引擎靠读回确认残留 1 已复位，保证每次触发都有 0→1 上升沿。
            new HardwareAddressPoint(nameof(a.CameraTrigger), a.CameraTrigger, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_CameraTrigger"),
            new HardwareAddressPoint(nameof(a.ZeroAngle), a.ZeroAngle, AddressAccess.Read, AddressKind.Double, "ADDR_RW_ZeroAngle"),
            new HardwareAddressPoint(nameof(a.CameraReady), a.CameraReady, AddressAccess.ReadWrite, AddressKind.UInt16, "ADDR_RW_CameraReady"),
            new HardwareAddressPoint(nameof(a.RotationDirection), a.RotationDirection, AddressAccess.Read, AddressKind.UInt16, "ADDR_RW_RotationDirection"),
            new HardwareAddressPoint(nameof(a.RotationalSpeed), a.RotationalSpeed, AddressAccess.Read, AddressKind.Float, "ADDR_RW_RotationalSpeed"),
        ]);
    }
}
