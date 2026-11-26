// ============================================================================
//  文件：Fy072Options.cs
//  说明：FY072 采集盒两条通讯通道（UDP 实时采集 / Modbus-RTU 参数设置）的
//        配置选项模型。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.FY072.Models;

/// <summary>FY072 NET UDP 实时采集通道配置</summary>
public sealed class Fy072UdpOptions
{
    /// <summary>采集器名称（注册到采集器管理器的唯一标识）</summary>
    public string Name { get; set; } = "FY072";

    /// <summary>本地监听 IP（PC 网卡地址，须与设备同网段）</summary>
    public string LocalIp { get; set; } = "192.168.0.1";

    /// <summary>本地监听端口（须与设备配置的服务器端口一致）</summary>
    public int LocalPort { get; set; } = 9000;

    /// <summary>设备 IP</summary>
    public string DeviceIp { get; set; } = "192.168.0.2";

    /// <summary>设备命令端口</summary>
    public int DevicePort { get; set; } = 9000;

    /// <summary>
    /// 连接探测超时(ms，默认 3000)：启动监听后必须在此窗口内收到设备有效上行帧
    /// 才判连接成功（前半段无上行时会发一帧 0x20 链路探测激活上报）；
    /// 超时未收到则判连接失败（设备不在线或地址/端口配置有误）
    /// </summary>
    public int ConnectProbeTimeoutMs { get; set; } = 3000;
}

/// <summary>FY072 Modbus-RTU 参数设置通道配置（默认 115200/8/N/1）</summary>
public sealed class Fy072ModbusOptions
{
    /// <summary>客户端名称（标识用途）</summary>
    public string Name { get; set; } = "FY072-Modbus";

    /// <summary>串口名称（如 COM3）</summary>
    public string PortName { get; set; } = "COM1";

    /// <summary>默认从站地址（1~32，方法调用未显式指定时使用）</summary>
    public byte SlaveId { get; set; } = 1;

    /// <summary>波特率（采集盒子固定 115200）</summary>
    public int BaudRate { get; set; } = 115200;

    /// <summary>串口读超时(ms)</summary>
    public int ReadTimeout { get; set; } = 1000;

    /// <summary>串口写超时(ms)</summary>
    public int WriteTimeout { get; set; } = 1000;
}
