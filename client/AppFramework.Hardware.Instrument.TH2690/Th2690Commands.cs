using System.Globalization;

namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>
/// TH2690 命令定义（手册 V1.8@2026.09 核对）。
/// <para>
/// 通用 <c>SendAsync</c>/<c>QueryAsync</c> 仅校验命令非空，不限制指令种类，
/// 调试页与模块均可直接下发配置、加压与查询命令。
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
    public const string MeasureModeContinuous = "SYS:MEAS:MODE CONT";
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

    /// <summary>高阻量程：1=自动，2..10=固定档（2..4 固定 200V，5..10 固定 20V），11=手动（可自定义电压）。</summary>
    public static string ResistanceRange(int range) => $"RES:RANGE {range}";

    /// <summary>测试速度：FAST / MID / SLOW。</summary>
    public static string ResistanceSpeed(string speed) => $"RES:SPEED {speed}";

    /// <summary>高阻计算模式：VM（电压表实测）/ VS（源设定值）。</summary>
    public static string CalculationMode(string mode) => $"RES:COMP {mode}";

    /// <summary>触发延时（秒）。</summary>
    public static string TriggerDelay(double seconds) => $"SYS:TRIG:DELAY {Format(seconds)}";

    /// <summary>源启动延时（秒）。</summary>
    public static string SourceStartDelay(double seconds) => $"SYS:SOUR:DELAY {Format(seconds)}";

    // ===== 加压动作命令：调试页与受控测量序列均可直接下发 =====

    public const string AmmeterOn = "FUNC:AMMET ON";
    public const string SourceOn = "FUNC:SRC ON";
    public const string Run = "FUNC:RUN";

    public static bool IsAllowedQuery(string? command) => !string.IsNullOrWhiteSpace(command);

    public static bool IsAllowedSend(string? command) => !string.IsNullOrWhiteSpace(command);

    public static string ValidateQuery(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new ArgumentException("TH2690 command cannot be empty.", nameof(command));
        return command.Trim();
    }

    public static string ValidateSend(string? command)
    {
        if (string.IsNullOrWhiteSpace(command))
            throw new ArgumentException("TH2690 command cannot be empty.", nameof(command));
        return command.Trim();
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
