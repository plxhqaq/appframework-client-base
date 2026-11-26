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

    /// <summary>心跳读地址（连接验链路与探活寄存器）</summary>
    public string HeartbeatAddress { get; set; } = "DM0";

    /// <summary>连接超时(ms)</summary>
    public int ConnectTimeoutMs { get; set; } = 1000;

    /// <summary>接收超时(ms)</summary>
    public int ReceiveTimeoutMs { get; set; } = 1000;
}
