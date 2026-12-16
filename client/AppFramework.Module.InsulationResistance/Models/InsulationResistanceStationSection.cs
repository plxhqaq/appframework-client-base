using AppFramework.Core.Config.Model;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>每个测试类型一份工位配置；地址块显式配置，站号不参与计算。</summary>
public sealed class InsulationResistanceStationSection
{
    [ConfigRange(1, 24, DecimalPlaces = 0, Increment = 1)]
    public int BarcodeLength { get; set; } = 19;
    [ConfigRange(0, 10, DecimalPlaces = 0, Increment = 1)]
    public int NgRetryCount { get; set; } = 2;
    public bool TimestampFallbackWhenBarcodeEmpty { get; set; }

    /// <summary>工站内部 PLC 心跳回显地址（空 = 不读回显）</summary>
    public string PlcHeartbeatReadAddress { get; set; } = string.Empty;

    /// <summary>工站内部 PLC 心跳写入地址（空 = 不写心跳）</summary>
    public string PlcHeartbeatWriteAddress { get; set; } = string.Empty;

    [ConfigRange(100, 60000, DecimalPlaces = 0, Increment = 1)]
    public int PlcHeartbeatPeriodMs { get; set; } = 1000;

    [ConfigRange(100, 120000, DecimalPlaces = 0, Increment = 1)]
    public int PlcHeartbeatTimeoutMs { get; set; } = 3000;

    public List<InsulationResistanceSubStation> SubStations { get; set; } = [new()];
}

public sealed class InsulationResistanceSubStation
{
    public string Name { get; set; } = "工位1";
    [ConfigRange(0, 65472, DecimalPlaces = 0, Increment = 1)]
    public int AddressStart { get; set; } = 300;
    [ConfigRange(1, 16, DecimalPlaces = 0, Increment = 1)]
    public int FirstChannel { get; set; } = 1;
    [ConfigRange(1, 16, DecimalPlaces = 0, Increment = 1)]
    public int ChannelCount { get; set; } = 1;
    public bool Enabled { get; set; } = true;
    public int LastChannel => FirstChannel + ChannelCount - 1;
}
