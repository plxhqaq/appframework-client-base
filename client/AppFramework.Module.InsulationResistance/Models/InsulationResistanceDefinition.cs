using System.Globalization;
using AppFramework.Core.Config.Model.Configuration;

namespace AppFramework.Module.InsulationResistance.Models;

/// <summary>模块身份与仪表种类的稳定声明；TH2690 为唯一绝缘测试仪表。</summary>
public sealed record InsulationResistanceDefinition(
    string ModuleId,
    string DisplayNameKey,
    string InstrumentTypeId,
    string Unit,
    Func<InsulationResistanceProfileSection> CreateProfile)
{
    public IReadOnlyList<string> SupportedInstrumentTypeIds { get; init; } = [InstrumentTypeId];

    public static InsulationResistanceDefinition Instance { get; } = new(
        "InsulationResistance", "MOD_InsulationResistance", HardwareDeviceTypes.TH2690, "Ω",
        static () => new InsulationResistanceProfileSection());

    public static InsulationResistanceChannelConfig Channel(int id, double lower, double upper, bool enabled) => new()
    {
        ChannelId = id,
        Label = $"CH{id}",
        RangeText = FormatRange(lower, upper),
        LowerLimit = lower,
        UpperLimit = upper,
        Enabled = enabled
    };

    public static string FormatRange(double lower, double upper) =>
        $"[{lower.ToString("R", CultureInfo.InvariantCulture)},{upper.ToString("R", CultureInfo.InvariantCulture)}]";
}
