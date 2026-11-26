// ============================================================================
//  文件：Fy072UdpModels.cs
//  说明：FY072 采集盒子 NET UDP 输出协议相关的数据模型与命令常量。
//        与 Fy072UdpCollector.cs 配套，自 ForceDisplacementBoxTool 的
//        NetUdpModels.cs 移植（协议语义保持不变）。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.FY072.Models;

/// <summary>UDP 协议命令码</summary>
public static class UdpCommand
{
    /// <summary>主机→设备 写参数请求</summary>
    public const byte M2S_AskWritePar = 0x04;
    /// <summary>设备→主机 写参数响应</summary>
    public const byte S2M_AckWritePar = 0x06;
    /// <summary>主机→设备 写控制命令</summary>
    public const byte M2S_AskDoCmd = 0x12;
    /// <summary>设备→主机 控制命令响应</summary>
    public const byte S2M_AckDoCmd = 0x13;
    /// <summary>设备→主机 实时数据输出(重量+编码器)</summary>
    public const byte S2M_RealtimeData = 0x10;

    /// <summary>帧头1</summary>
    public const byte Header1 = 0xAA;
    /// <summary>帧头2</summary>
    public const byte Header2 = 0x55;
    /// <summary>广播ID</summary>
    public const byte BroadcastId = 0xFF;
}

/// <summary>可读写的参数索引(写参数命令 0x04 使用)</summary>
public enum UdpParameter : byte
{
    /// <summary>上限报警值(int32)</summary>
    UpperLimit = 0,
    /// <summary>下限报警值(int32)</summary>
    LowerLimit = 1
}

/// <summary>控制命令索引(控制命令 0x12 使用)</summary>
public enum UdpControlIndex : byte
{
    /// <summary>重量清零</summary>
    WeightZero = 0,
    /// <summary>编码器计数清零</summary>
    EncoderCountZero = 1
}

/// <summary>
/// 单个实时采样：重量 + 编码器。
/// 设备侧原始输出为 24 位有符号整数；总线上为应用换算系数与清零值后的物理值。
/// </summary>
public readonly struct RealtimeSample
{
    /// <summary>重量值（总线上为应用换算系数与清零值后的物理值）</summary>
    public double Weight { get; init; }
    /// <summary>编码器值（总线上为应用换算系数与清零值后的物理值）</summary>
    public double Encoder { get; init; }
}

/// <summary>一帧实时数据输出(可含多组 重量+编码器)</summary>
public readonly struct RealtimeDataFrame
{
    /// <summary>来源地址</summary>
    public System.Net.IPEndPoint? Remote { get; init; }
    /// <summary>采样组</summary>
    public RealtimeSample[] Samples { get; init; }
    /// <summary>接收时间</summary>
    public DateTime Timestamp { get; init; }
}

/// <summary>收到响应(写参数/控制命令)</summary>
public readonly struct UdpAckFrame
{
    /// <summary>命令码</summary>
    public byte Cmd { get; init; }
    /// <summary>索引</summary>
    public byte Index { get; init; }
    /// <summary>数据</summary>
    public byte[] Data { get; init; }
    /// <summary>来源地址</summary>
    public System.Net.IPEndPoint? Remote { get; init; }
}
