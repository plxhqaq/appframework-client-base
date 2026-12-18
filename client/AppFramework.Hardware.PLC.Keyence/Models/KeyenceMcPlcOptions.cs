namespace AppFramework.Hardware.PLC.Keyence.Models;

/// <summary>基恩士 MC 协议 PLC 客户端配置（QnA 兼容 3E 帧，TCP）。</summary>
public sealed class KeyenceMcPlcOptions
{
    /// <summary>PLC 名称标识（注册到 PLC 管理器的唯一键）</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>PLC IP 地址</summary>
    public string IpAddress { get; set; } = "192.168.0.10";

    /// <summary>MC 协议端口（基恩士默认 5000）</summary>
    public int Port { get; set; } = 5000;

    /// <summary>
    /// PLC→上位机心跳请求字（点位表 DM3000）：连接验链路、探活与共享心跳轮询均读取该地址，
    /// PLC 写入 1 发起一次心跳交互。
    /// </summary>
    public string HeartbeatAddress { get; set; } = "DM3000";

    /// <summary>
    /// 上位机→PLC 心跳应答字（点位表 DM3002）：收到请求后由硬件层依次写 0、1 完成应答；
    /// 同一 PLC 实例内的所有电阻/电容模块共享这一份心跳，模块不单独维护内部心跳。
    /// </summary>
    public string HeartbeatWriteAddress { get; set; } = "DM3002";

    /// <summary>连接超时(ms)</summary>
    public int ConnectTimeoutMs { get; set; } = 1000;

    /// <summary>接收超时(ms)</summary>
    public int ReceiveTimeoutMs { get; set; } = 1000;
}
