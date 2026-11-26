// ============================================================================
//  文件：ModbusTcpPlcOptions.cs
//  说明：Modbus-TCP PLC 通讯配置（基于 HslCommunication 实现）。
// ============================================================================

using HslCommunication.Core;

namespace AppFramework.Hardware.PLC.Modbus.Models;

/// <summary>
/// Modbus-TCP PLC 客户端配置。
/// 默认值与旧三工位扭力程序（PLCUtils.cs）保持一致：
/// 站号 1、超时 1000ms、DataFormat.CDAB、IsStringReverse=true。
/// </summary>
public sealed class ModbusTcpPlcOptions
{
    /// <summary>PLC 名称标识（注册到 PLC 管理器的唯一键）</summary>
    public string Name { get; set; } = "ModbusTcpPlc";

    /// <summary>PLC IP 地址</summary>
    public string IpAddress { get; set; } = "192.168.0.10";

    /// <summary>Modbus-TCP 端口（标准 502）</summary>
    public int Port { get; set; } = 502;

    /// <summary>站号/从站地址</summary>
    public byte Station { get; set; } = 1;

    /// <summary>连接超时(ms)</summary>
    public int ConnectTimeoutMs { get; set; } = 1000;

    /// <summary>接收超时(ms)</summary>
    public int ReceiveTimeoutMs { get; set; } = 1000;

    /// <summary>32 位数据字序（旧程序固定 CDAB）</summary>
    public DataFormat DataFormat { get; set; } = DataFormat.CDAB;

    /// <summary>字符串字节序反转（旧程序固定 true）</summary>
    public bool IsStringReverse { get; set; } = true;

    /// <summary>字符串读写的固定长度（字符数）</summary>
    public ushort StringLength { get; set; } = 32;

    /// <summary>
    /// 心跳读地址（探活/连接验链路寄存器，代码默认与旧程序硬编码 "100" 逐字一致；
    /// 声明为固定心跳读槽 HardwareLogicalAddress.HeartbeatRead，本轮不做配置 UI）
    /// </summary>
    public string HeartbeatAddress { get; set; } = "100";

    /// <summary>
    /// 心跳写地址（双向心跳设备的喂狗/下发寄存器，声明为固定心跳写槽 HeartbeatWrite；
    /// 默认 null = 不启用写向，保持现有仅读探活行为等价）
    /// </summary>
    public string? HeartbeatWriteAddress { get; set; }
}
