using AppFramework.Core.Config.Model;

namespace AppFramework.Module.InternalResistance.Models;

/// <summary>内腔电阻子站配置（仅保留结果/卡片身份，PLC 地址由工位号映射写死）。</summary>
public sealed class InternalResistanceSubStation
{
    public string Name { get; set; } = "工位1";

    public bool Enabled { get; set; } = true;

    public static List<InternalResistanceSubStation> CreateDefaults() =>
    [
        new() { Name = "工位1" }
    ];
}
