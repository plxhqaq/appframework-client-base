using AppFramework.Core.Config.Model;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>每个测试类型一份工位配置；PLC 地址与心跳由模块内工位映射写死，不开放设置。</summary>
public sealed class InsulationResistanceStationSection
{
    /// <summary>序列号首地址（DM+数字或纯数字；留空按 PLC 工位号使用默认条码地址）</summary>
    public string SerialNumberStartAddress { get; set; } = string.Empty;
    [ConfigRange(1, 24, DecimalPlaces = 0, Increment = 1)]
    public int BarcodeLength { get; set; } = 19;
    public bool TimestampFallbackWhenBarcodeEmpty { get; set; }
    /// <summary>等待 PLC 收结果完成信号超时（毫秒）；超时只记日志并继续后续流程</summary>
    [ConfigRange(100, 60000, DecimalPlaces = 0, Increment = 100)]
    public int ResultReceivedTimeoutMs { get; set; } = 1000;

    public List<InsulationResistanceSubStation> SubStations { get; set; } = [new()];
}

public sealed class InsulationResistanceSubStation
{
    public string Name { get; set; } = "工位1";
    public bool Enabled { get; set; } = true;
}
