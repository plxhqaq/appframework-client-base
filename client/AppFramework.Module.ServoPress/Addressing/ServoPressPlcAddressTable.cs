// ============================================================================
//  文件：ServoPressPlcAddressTable.cs
//  说明：伺服压机地址权限表（供回退 PLC 路径的 PlcAccessGuard 使用；专用 RTU 传输由模块
//        只经寄存器清单读写，不依赖本表）。覆盖：
//          · U5 监控区 5376..5473（只读）；
//          · 寄存器清单全部设置项（读写；32 位含高位地址）；
//          · 步序 H 区 64 步 × 文档字段（读写；32 位含高位）；
//          · F0/F1/F3/F4 命令与触发（读写/写）。
// ============================================================================

using AppFramework.Hardware.Addressing;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.ServoPress.Models;

namespace AppFramework.Module.ServoPress.Addressing;

public static class ServoPressPlcAddressTable
{
    public static IPlcAddressTable Create(int stationNumber)
    {
        _ = stationNumber; // 单站：寄存器地址不随工位偏移
        List<HardwareAddressPoint> points = [];

        // U5 监控区（只读）
        for (int addr = 5376; addr <= 5473; addr++)
        {
            points.Add(Read($"U5_{addr}", addr.ToString(), AddressKind.Int16, "ADDR_ServoPressMonitor"));
        }

        // 全部设置项（读写）
        foreach (ServoPressRegisterDescriptor d in ServoPressRegisterCatalog.All)
        {
            for (int i = 0; i < d.RegisterCount; i++)
            {
                points.Add(ReadWrite($"{d.Code}_{i}", (d.Address + i).ToString(), AddressKind.Int16, "ADDR_ServoPressSetting"));
            }
        }

        // 步序 H 区（64 步 × 文档字段 + 32 位高位）
        foreach (ServoPressStepFieldDescriptor field in ServoPressRegisterCatalog.StepFields)
        {
            for (int step = 1; step <= ServoPressPlcAddresses.MaxSteps; step++)
            {
                int baseAddr = ServoPressPlcAddresses.StepAddress(step, field.Offset);
                for (int i = 0; i < field.RegisterCount; i++)
                {
                    points.Add(ReadWrite($"H{step:00}_{field.Offset:00}_{i}", (baseAddr + i).ToString(), AddressKind.Int16, "ADDR_ServoPressStep"));
                }
            }
        }

        // 命令/触发寄存器（F0/F1/F3/F4；读写以兼容调试页回读）
        foreach (ushort cmd in new ushort[]
        {
            ServoPressPlcAddresses.AlarmClearCommand,
            ServoPressPlcAddresses.SoftwareEnableCommand,
            ServoPressPlcAddresses.RunTriggerSoftware,
            ServoPressPlcAddresses.StepJumpSoftware,
            ServoPressPlcAddresses.PauseSoftware,
            ServoPressPlcAddresses.EmergencyStopSoftware,
            ServoPressPlcAddresses.ResetToOriginSoftware,
            ServoPressPlcAddresses.AutoManualSwitchSoftware,
            ServoPressPlcAddresses.JogPositiveSoftware,
            ServoPressPlcAddresses.JogNegativeSoftware,
            ServoPressPlcAddresses.OriginCalibrationSoftware,
            ServoPressPlcAddresses.ZeroDriftCorrectionSoftware
        })
        {
            points.Add(ReadWrite($"CMD_{cmd}", cmd.ToString(), AddressKind.Int16, "ADDR_ServoPressCommand"));
        }

        for (int i = 0; i < ServoPressPlcAddresses.MaxSteps; i++)
        {
            points.Add(Write($"F4_{i:00}", (ServoPressPlcAddresses.SingleStepTriggerBase + i).ToString(), AddressKind.Int16, "ADDR_ServoPressSingleStepTrigger"));
        }

        return new PlcAddressTable(points);
    }

    private static HardwareAddressPoint Read(string key, string address, AddressKind kind, string descKey) =>
        new(key, address, AddressAccess.Read, kind, descKey);

    private static HardwareAddressPoint Write(string key, string address, AddressKind kind, string descKey) =>
        new(key, address, AddressAccess.Write, kind, descKey);

    private static HardwareAddressPoint ReadWrite(string key, string address, AddressKind kind, string descKey) =>
        new(key, address, AddressAccess.ReadWrite, kind, descKey);
}
