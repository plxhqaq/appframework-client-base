// ============================================================================
//  文件：C2A4Channels.cs
//  说明：C2A4 采集卡数据通道 Id 常量（与 C2A4CollectorPlugin 描述符声明一致）。
//        一张物理卡 6 通道：Analog0..Analog3（模拟量·力/扭矩）+ Encoder0/Encoder1（编码器·位移）。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.C2A4.Plugins;

/// <summary>C2A4 采集卡数据通道 Id 常量</summary>
public static class C2A4Channels
{
    /// <summary>模拟量通道 0（力/扭矩）</summary>
    public const string Analog0 = "Analog0";

    /// <summary>模拟量通道 1（力/扭矩）</summary>
    public const string Analog1 = "Analog1";

    /// <summary>模拟量通道 2（力/扭矩）</summary>
    public const string Analog2 = "Analog2";

    /// <summary>模拟量通道 3（力/扭矩）</summary>
    public const string Analog3 = "Analog3";

    /// <summary>编码器通道 0（位移）</summary>
    public const string Encoder0 = "Encoder0";

    /// <summary>编码器通道 1（位移）</summary>
    public const string Encoder1 = "Encoder1";

    /// <summary>模拟量通道数（0..AnalogCount-1）</summary>
    public const int AnalogCount = 4;

    /// <summary>编码器通道数（0..EncoderCount-1）</summary>
    public const int EncoderCount = 2;

    /// <summary>全部通道 Id（顺序：Analog0..3 / Encoder0..1，与采样缓冲列序一致）</summary>
    public static readonly string[] All =
    {
        Analog0, Analog1, Analog2, Analog3, Encoder0, Encoder1
    };

    /// <summary>按 Id 判断是否为编码器通道</summary>
    public static bool IsEncoder(string channelId)
        => channelId == Encoder0 || channelId == Encoder1;

    /// <summary>按 Id 返回其在 6 值采样中的列索引（Analog0..3=0..3，Encoder0/1=4/5）；未知返回 -1</summary>
    public static int IndexOf(string channelId) => channelId switch
    {
        Analog0 => 0,
        Analog1 => 1,
        Analog2 => 2,
        Analog3 => 3,
        Encoder0 => 4,
        Encoder1 => 5,
        _ => -1
    };
}
