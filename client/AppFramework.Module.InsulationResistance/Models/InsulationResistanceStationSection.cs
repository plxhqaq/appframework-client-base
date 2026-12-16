using AppFramework.Core.Config.Model;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>每个测试类型一份工位配置；PLC 地址与心跳由模块内工位映射写死，不开放设置。</summary>
public sealed class InsulationResistanceStationSection
{
    [ConfigRange(1, 24, DecimalPlaces = 0, Increment = 1)]
    public int BarcodeLength { get; set; } = 19;
    public bool TimestampFallbackWhenBarcodeEmpty { get; set; }

    public List<InsulationResistanceSubStation> SubStations { get; set; } = [new()];
}

public sealed class InsulationResistanceSubStation
{
    public string Name { get; set; } = "工位1";
    public bool Enabled { get; set; } = true;
}
