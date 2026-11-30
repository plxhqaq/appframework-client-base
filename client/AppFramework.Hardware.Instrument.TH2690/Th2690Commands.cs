namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>TH2690 白名单命令。驱动不提供自由命令执行或测量结果解析。</summary>
public static class Th2690Commands
{
    public const string IdentityQuery = "*IDN?";
    public const string SourceFunctionQuery = "FUNC:SRC?";
    public const string AmmeterFunctionQuery = "FUNC:AMMET?";
    public const string AutoReturnQuery = "FUNC:AUTORETURN?";

    public const string Stop = "FUNC:STOP";
    public const string SourceOff = "FUNC:SRC OFF";
    public const string AmmeterOff = "FUNC:AMMET OFF";

    public static IReadOnlyList<string> SafetyStopSequence { get; } =
        [Stop, SourceOff, AmmeterOff];

    private static readonly HashSet<string> AllowedQueries = new(StringComparer.OrdinalIgnoreCase)
    {
        IdentityQuery,
        SourceFunctionQuery,
        AmmeterFunctionQuery,
        AutoReturnQuery
    };

    private static readonly HashSet<string> AllowedSends = new(StringComparer.OrdinalIgnoreCase)
    {
        Stop,
        SourceOff,
        AmmeterOff
    };

    public static bool IsAllowedQuery(string? command)
        => TryNormalize(command, out string normalized) && AllowedQueries.Contains(normalized);

    public static bool IsAllowedSend(string? command)
        => TryNormalize(command, out string normalized) && AllowedSends.Contains(normalized);

    public static string ValidateQuery(string? command)
    {
        if (!TryNormalize(command, out string normalized) || !AllowedQueries.Contains(normalized))
        {
            throw new ArgumentException(
                "TH2690 permits only *IDN?, FUNC:SRC?, FUNC:AMMET? and FUNC:AUTORETURN? queries.",
                nameof(command));
        }

        return normalized;
    }

    public static string ValidateSend(string? command)
    {
        if (!TryNormalize(command, out string normalized) || !AllowedSends.Contains(normalized))
        {
            throw new ArgumentException(
                "TH2690 permits only controlled safety commands: FUNC:STOP, FUNC:SRC OFF and FUNC:AMMET OFF.",
                nameof(command));
        }

        return normalized;
    }

    private static bool TryNormalize(string? command, out string normalized)
    {
        normalized = command?.Trim() ?? string.Empty;
        return normalized.Length > 0
            && !normalized.Contains('\r', StringComparison.Ordinal)
            && !normalized.Contains('\n', StringComparison.Ordinal);
    }
}
