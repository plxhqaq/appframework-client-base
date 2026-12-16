using System.Globalization;

namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>
/// TH2690 白名单命令（手册 V1.8@2026.09 核对）。
/// <para>
/// 通用 <c>SendAsync</c> 只放行「不会加压」的配置命令与受控安全命令；
/// <c>FUNC:SRC ON</c> / <c>FUNC:AMMET ON</c> / <c>FUNC:RUN</c> 属于加压动作，
/// <b>一律不在通用白名单内</b>——调试页与自由命令无法加压，只能经
/// <see cref="Th2690Device.ExecuteMeasurementAsync"/> 的受控序列下发。
/// </para>
/// <para>
/// 驱动不解析测量结果：<c>FETCH:*?</c> 的回包格式手册未给出样例，
/// 由模块侧解析器按实机样本冻结。
/// </para>
/// </summary>
public static class Th2690Commands
{
    // ===== 查询（只读，不改变仪器状态） =====

    public const string IdentityQuery = "*IDN?";
    public const string FunctionQuery = "FUNC:FUNC?";
    public const string SourceFunctionQuery = "FUNC:SRC?";
    public const string AmmeterFunctionQuery = "FUNC:AMMET?";
    public const string AutoReturnQuery = "FUNC:AUTORETURN?";
    public const string MeasureModeQuery = "SYS:MEAS:MODE?";
    public const string InterlockQuery = "SYS:INTERLOCK?";
    public const string SourceRangeQuery = "SRC:RANGE?";
    public const string SourceValueQuery = "SRC:VALUE?";
    public const string SourceOffStateQuery = "SRC:OFFS?";
    public const string GroundModeQuery = "SRC:GND?";
    public const string CurrentLimitResistorQuery = "SRC:RES?";
    public const string ResistanceRangeQuery = "RES:RANGE?";
    public const string ResistanceSpeedQuery = "RES:SPEED?";
    public const string CalculationModeQuery = "RES:COMP?";
    public const string TriggerDelayQuery = "SYS:TRIG:DELAY?";
    public const string SourceStartDelayQuery = "SYS:SOUR:DELAY?";
    public const string FetchTimeQuery = "FETCH:TIME?";
    public const string FetchResistanceQuery = "FETCH:RES?";
    public const string FetchAllWithStatusQuery = "FETCH:ALL_S?";

    // ===== 受控安全命令 =====

    public const string Stop = "FUNC:STOP";
    public const string SourceOff = "FUNC:SRC OFF";
    public const string AmmeterOff = "FUNC:AMMET OFF";
    public const string ClearError = "HAND:ERROR";

    public static IReadOnlyList<string> SafetyStopSequence { get; } =
        [Stop, SourceOff, AmmeterOff];

    /// <summary>自动返回测量收尾序列：停止、关源、关电流表，并关闭自动返回。</summary>
    public static IReadOnlyList<string> AutoReturnCleanupSequence { get; } =
        [Stop, SourceOff, AmmeterOff, AutoReturnOff];

    // ===== 配置命令（仅在源关闭状态下下发，不产生高压） =====

    public const string FunctionResistance = "FUNC:FUNC RES";
    public const string MeasureModeSingle = "SYS:MEAS:MODE SING";
    public const string AutoReturnOn = "FUNC:AUTORETURN ON";
    public const string AutoReturnOff = "FUNC:AUTORETURN OFF";
    public const string ZeroOff = "FUNC:ZERO OFF";
    public const string InterlockOn = "SYS:INTERLOCK ON";
    public const string InterlockOff = "SYS:INTERLOCK OFF";

    /// <summary>电压源量程：1=−20~20V，2=0~1000V，3=−1000~0V。</summary>
    public static string SourceRange(int range) => $"SRC:RANGE {range}";

    /// <summary>电压源输出设定值（伏）。</summary>
    public static string SourceValue(double volts) => $"SRC:VALUE {Format(volts)}";

    /// <summary>源关闭状态：HIGHZ / NORMAL / ZERO。</summary>
    public static string SourceOffState(string state) => $"SRC:OFFS {state}";

    /// <summary>接地模式：CCOM / FLOAT。</summary>
    public static string GroundMode(string mode) => $"SRC:GND {mode}";

    /// <summary>限流电阻：HIGH（20MΩ）/ ZERO。</summary>
    public static string CurrentLimitResistor(string value) => $"SRC:RES {value}";

    /// <summary>高阻量程：1=自动，2..10=固定档，11=手动。</summary>
    public static string ResistanceRange(int range) => $"RES:RANGE {range}";

    /// <summary>测试速度：FAST / MID / SLOW。</summary>
    public static string ResistanceSpeed(string speed) => $"RES:SPEED {speed}";

    /// <summary>高阻计算模式：VM（电压表实测）/ VS（源设定值）。</summary>
    public static string CalculationMode(string mode) => $"RES:COMP {mode}";

    /// <summary>触发延时（秒）。</summary>
    public static string TriggerDelay(double seconds) => $"SYS:TRIG:DELAY {Format(seconds)}";

    /// <summary>源启动延时（秒）。</summary>
    public static string SourceStartDelay(double seconds) => $"SYS:SOUR:DELAY {Format(seconds)}";

    // ===== 加压动作：仅受控测量序列内部使用，通用白名单一律拒绝 =====

    internal const string AmmeterOn = "FUNC:AMMET ON";
    internal const string SourceOn = "FUNC:SRC ON";
    internal const string Run = "FUNC:RUN";

    private static readonly HashSet<string> AllowedQueries = new(StringComparer.OrdinalIgnoreCase)
    {
        IdentityQuery,
        FunctionQuery,
        SourceFunctionQuery,
        AmmeterFunctionQuery,
        AutoReturnQuery,
        MeasureModeQuery,
        InterlockQuery,
        SourceRangeQuery,
        SourceValueQuery,
        SourceOffStateQuery,
        GroundModeQuery,
        CurrentLimitResistorQuery,
        ResistanceRangeQuery,
        ResistanceSpeedQuery,
        CalculationModeQuery,
        TriggerDelayQuery,
        SourceStartDelayQuery,
        FetchTimeQuery,
        FetchResistanceQuery,
        FetchAllWithStatusQuery
    };

    private static readonly HashSet<string> AllowedSends = new(StringComparer.OrdinalIgnoreCase)
    {
        Stop,
        SourceOff,
        AmmeterOff,
        ClearError,
        FunctionResistance,
        MeasureModeSingle,
        AutoReturnOn,
        AutoReturnOff,
        ZeroOff,
        InterlockOn,
        InterlockOff
    };

    private static readonly (string Prefix, string[] Values)[] AllowedTokenSends =
    [
        ("SRC:OFFS ", ["HIGHZ", "NORMAL", "ZERO"]),
        ("SRC:GND ", ["CCOM", "FLOAT"]),
        ("SRC:RES ", ["HIGH", "ZERO"]),
        ("RES:SPEED ", ["FAST", "MID", "SLOW"]),
        ("RES:COMP ", ["VM", "VS"])
    ];

    private static readonly (string Prefix, int Min, int Max)[] AllowedIntegerSends =
    [
        ("SRC:RANGE ", 1, 3),
        ("RES:RANGE ", 1, 11)
    ];

    private static readonly (string Prefix, double Min, double Max)[] AllowedNumericSends =
    [
        ("SRC:VALUE ", -1000, 1000),
        ("SYS:TRIG:DELAY ", 0, 3600),
        ("SYS:SOUR:DELAY ", 0, 3600)
    ];

    public static bool IsAllowedQuery(string? command)
        => TryNormalize(command, out string normalized) && AllowedQueries.Contains(normalized);

    public static bool IsAllowedSend(string? command)
        => TryNormalize(command, out string normalized) && IsAllowedSendCore(normalized);

    public static string ValidateQuery(string? command)
    {
        if (!TryNormalize(command, out string normalized) || !AllowedQueries.Contains(normalized))
        {
            throw new ArgumentException(
                "TH2690 permits only identity, state, configuration-readback and FETCH queries.",
                nameof(command));
        }

        return normalized;
    }

    public static string ValidateSend(string? command)
    {
        if (!TryNormalize(command, out string normalized) || !IsAllowedSendCore(normalized))
        {
            throw new ArgumentException(
                "TH2690 permits only controlled safety commands and source-off configuration; "
                + "energizing commands (FUNC:SRC ON / FUNC:AMMET ON / FUNC:RUN) are reserved for the controlled measurement sequence.",
                nameof(command));
        }

        return normalized;
    }

    private static bool IsAllowedSendCore(string normalized)
    {
        if (AllowedSends.Contains(normalized))
        {
            return true;
        }

        foreach ((string prefix, string[] values) in AllowedTokenSends)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                string argument = normalized[prefix.Length..].Trim();
                return values.Contains(argument, StringComparer.OrdinalIgnoreCase);
            }
        }

        foreach ((string prefix, int min, int max) in AllowedIntegerSends)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && int.TryParse(normalized[prefix.Length..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value))
            {
                return value >= min && value <= max;
            }
        }

        foreach ((string prefix, double min, double max) in AllowedNumericSends)
        {
            if (normalized.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                && double.TryParse(normalized[prefix.Length..].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                && double.IsFinite(value))
            {
                return value >= min && value <= max;
            }
        }

        return false;
    }

    private static bool TryNormalize(string? command, out string normalized)
    {
        normalized = command?.Trim() ?? string.Empty;
        return normalized.Length > 0
            && !normalized.Contains('\r', StringComparison.Ordinal)
            && !normalized.Contains('\n', StringComparison.Ordinal);
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
