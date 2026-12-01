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
            new HardwareAddressPoint(nameof(a.Start), a.Start, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.Start)),
            new HardwareAddressPoint(nameof(a.CylinderControl), a.CylinderControl, AddressAccess.Write, AddressKind.UInt16, nameof(a.CylinderControl)),
            new HardwareAddressPoint(nameof(a.CylinderReady), a.CylinderReady, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.CylinderReady)),
            new HardwareAddressPoint(nameof(a.LoadControl), a.LoadControl, AddressAccess.Write, AddressKind.UInt16, nameof(a.LoadControl)),
            new HardwareAddressPoint(nameof(a.LoadReady), a.LoadReady, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.LoadReady)),
            new HardwareAddressPoint(nameof(a.PhotoControl), a.PhotoControl, AddressAccess.Write, AddressKind.UInt16, nameof(a.PhotoControl)),
            new HardwareAddressPoint(nameof(a.PhotoReady), a.PhotoReady, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.PhotoReady)),
            new HardwareAddressPoint(nameof(a.Alarm), a.Alarm, AddressAccess.Read, AddressKind.UInt16, nameof(a.Alarm)),
            new HardwareAddressPoint(nameof(a.HeightTrigger), a.HeightTrigger, AddressAccess.Write, AddressKind.UInt16, nameof(a.HeightTrigger)),
            new HardwareAddressPoint(nameof(a.HeightValue), a.HeightValue, AddressAccess.Read, AddressKind.Double, nameof(a.HeightValue)),
            new HardwareAddressPoint(nameof(a.HeightReady), a.HeightReady, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.HeightReady)),
            new HardwareAddressPoint(nameof(a.RotationalSpeed), a.RotationalSpeed, AddressAccess.Read, AddressKind.Float, nameof(a.RotationalSpeed)),
        ]);
    }

    public static IPlcAddressTable CreateVision(int stationNumber)
    {
        RightWiperPlcAddresses a = RightWiperPlcAddresses.CreateForStation(stationNumber);
        return new PlcAddressTable(
        [
            new HardwareAddressPoint(nameof(a.Start), a.Start, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.Start)),
            new HardwareAddressPoint(nameof(a.CylinderControl), a.CylinderControl, AddressAccess.Write, AddressKind.UInt16, nameof(a.CylinderControl)),
            new HardwareAddressPoint(nameof(a.CylinderReady), a.CylinderReady, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.CylinderReady)),
            new HardwareAddressPoint(nameof(a.LoadControl), a.LoadControl, AddressAccess.Write, AddressKind.UInt16, nameof(a.LoadControl)),
            new HardwareAddressPoint(nameof(a.LoadReady), a.LoadReady, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.LoadReady)),
            new HardwareAddressPoint(nameof(a.PhotoControl), a.PhotoControl, AddressAccess.Write, AddressKind.UInt16, nameof(a.PhotoControl)),
            new HardwareAddressPoint(nameof(a.PhotoReady), a.PhotoReady, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.PhotoReady)),
            new HardwareAddressPoint(nameof(a.Alarm), a.Alarm, AddressAccess.Read, AddressKind.UInt16, nameof(a.Alarm)),
            new HardwareAddressPoint(nameof(a.CameraTrigger), a.CameraTrigger, AddressAccess.Write, AddressKind.UInt16, nameof(a.CameraTrigger)),
            new HardwareAddressPoint(nameof(a.ZeroAngle), a.ZeroAngle, AddressAccess.Read, AddressKind.Double, nameof(a.ZeroAngle)),
            new HardwareAddressPoint(nameof(a.CameraReady), a.CameraReady, AddressAccess.ReadWrite, AddressKind.UInt16, nameof(a.CameraReady)),
            new HardwareAddressPoint(nameof(a.RotationDirection), a.RotationDirection, AddressAccess.Read, AddressKind.UInt16, nameof(a.RotationDirection)),
            new HardwareAddressPoint(nameof(a.RotationalSpeed), a.RotationalSpeed, AddressAccess.Read, AddressKind.Float, nameof(a.RotationalSpeed)),
        ]);
    }
}
