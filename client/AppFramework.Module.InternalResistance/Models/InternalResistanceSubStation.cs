using AppFramework.Core.Config.Model;

namespace AppFramework.Module.InternalResistance.Models;

/// <summary>内腔电阻子站配置（地址块与通道窗口互不推导）。</summary>
public sealed class InternalResistanceSubStation
{
    public string Name { get; set; } = "左";

    /// <summary>PLC DM 起始地址（本子站握手块基址）</summary>
    [ConfigRange(0, 60000, DecimalPlaces = 0, Increment = 1)]
    public int AddressStart { get; set; } = 300;

    [ConfigRange(1, 64, DecimalPlaces = 0, Increment = 1)]
    public int FirstChannel { get; set; } = 1;

    [ConfigRange(1, 64, DecimalPlaces = 0, Increment = 1)]
    public int ChannelCount { get; set; } = 8;

    public bool Enabled { get; set; } = true;

    public int LastChannel => FirstChannel + ChannelCount - 1;

    public static List<InternalResistanceSubStation> CreateDefaults() =>
    [
        new() { Name = "左", AddressStart = 300, FirstChannel = 1, ChannelCount = 8 },
        new() { Name = "右", AddressStart = 500, FirstChannel = 9, ChannelCount = 8 }
    ];
}
