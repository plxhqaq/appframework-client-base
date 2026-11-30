using System.Text.RegularExpressions;

namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>从 *IDN? 响应中识别明确的 TH2690 型号；不解析任何测量数据。</summary>
public sealed record Th2690Identity
{
    private static readonly Regex ModelPattern = new(
        @"(?<![A-Za-z0-9])TH2690(?![A-Za-z0-9])",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private Th2690Identity(string raw, IReadOnlyList<string> fields)
    {
        Raw = raw;
        Fields = fields;
    }

    public string Raw { get; }

    public string Model => "TH2690";

    public IReadOnlyList<string> Fields { get; }

    public string? Manufacturer => Fields.Count > 0 ? Fields[0] : null;

    public string? SerialNumber => Fields.Count > 2 ? Fields[2] : null;

    public string? FirmwareVersion => Fields.Count > 3 ? Fields[3] : null;

    public static bool TryParse(string? text, out Th2690Identity? identity)
    {
        identity = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        string raw = text.Trim();
        if (raw.Length > 4096 || !ModelPattern.IsMatch(raw))
        {
            return false;
        }

        string[] fields = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        identity = new Th2690Identity(raw, fields);
        return true;
    }
}
