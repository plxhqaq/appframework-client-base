// ============================================================================
//  文件：Fy072Channels.cs
//  说明：FY072 采集盒数据通道 Id 常量（与 Fy072CollectorPlugin 描述符声明一致）。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.FY072.Plugins;

/// <summary>FY072 采集盒数据通道 Id 常量</summary>
public static class Fy072Channels
{
    /// <summary>编码器通道（角度，对应采样 Encoder 值）</summary>
    public const string Encoder = "Encoder";

    /// <summary>重量通道（扭力，对应采样 Weight 值）</summary>
    public const string Weight = "Weight";
}
