using System.Globalization;

namespace AppFramework.Module.InsulationResistance.Testing;

/// <summary>TH2690 单次测量解析结果（<c>FETCH:ALL_S?</c>）。</summary>
/// <param name="HasValue">是否拿到有效电阻值（<c>--.--</c> 等无效标记为 false）。</param>
/// <param name="ResistanceOhms">高阻测试值，单位 Ω（手册 U 盘 CSV 样例为科学计数、无单位后缀）。</param>
/// <param name="ErrorCode">仪器错误码；非 0 表示有错。</param>
/// <param name="Raw">原始回包，保留用于现场比对。</param>
public readonly record struct Th2690MeasurementReading(
    bool HasValue,
    double ResistanceOhms,
    int ErrorCode,
    string Raw);

/// <summary>
/// TH2690 <c>FETCH:ALL_S?</c> 解析器。
/// <para>
/// 手册只给出字段顺序（1 电压、2 电流、3 电量、4 高阻、5 时间日期、6 电压源设定值、
/// 7 MATH、8 温度、9 湿度、10 错误码），<b>未给出 SCPI 回包样例</b>：分隔符与单位后缀
/// 需按实机样本冻结。因此本解析器先按逗号切分，不足 10 段时再按空白切分，
/// 任何拿不到 10 段或数值非法的情况一律判失败（fail-closed），绝不猜值。
/// </para>
/// <para>
/// 自动返回（<c>FUNC:AUTORETURN ON</c>）是 13 字段，<b>不能</b>用本解析器；
/// 引擎固定关闭自动返回。
/// </para>
/// </summary>
public static class Th2690MeasurementParser
{
    /// <summary>TH2690 <c>FETCH:ALL_S?</c> 的字段数。</summary>
    public const int ExpectedFieldCount = 10;

    /// <summary>高阻测试值所在字段序号（从 0 起）。</summary>
    private const int ResistanceFieldIndex = 3;

    /// <summary>错误码所在字段序号（从 0 起）。</summary>
    private const int ErrorCodeFieldIndex = 9;

    public static bool TryParse(string? response, out Th2690MeasurementReading reading, out string? error)
    {
        reading = default;
        error = null;

        if (string.IsNullOrWhiteSpace(response))
        {
            error = "TH2690 FETCH:ALL_S? 响应为空";
            return false;
        }

        string raw = response.Trim();
        string[] fields = raw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (fields.Length < ExpectedFieldCount)
        {
            // 不做空白回退：时间日期字段本身含空格，按空白切分会静默错位取到别的字段。
            // 分隔符与手册未给出的回包样例必须由实机样本确认后在此处冻结。
            error = $"TH2690 FETCH:ALL_S? 字段数不足（期望 {ExpectedFieldCount}，实际 {fields.Length}）：{raw}";
            return false;
        }

        if (!int.TryParse(fields[ErrorCodeFieldIndex], NumberStyles.Integer, CultureInfo.InvariantCulture, out int errorCode))
        {
            error = $"TH2690 FETCH:ALL_S? 错误码字段非法（{fields[ErrorCodeFieldIndex]}）：{raw}";
            return false;
        }

        string resistanceField = fields[ResistanceFieldIndex];
        if (IsInvalidMarker(resistanceField))
        {
            reading = new Th2690MeasurementReading(false, 0, errorCode, raw);
            return true;
        }

        if (!double.TryParse(resistanceField, NumberStyles.Float, CultureInfo.InvariantCulture, out double ohms)
            || !double.IsFinite(ohms))
        {
            error = $"TH2690 FETCH:ALL_S? 电阻字段非法（{resistanceField}）：{raw}";
            return false;
        }

        reading = new Th2690MeasurementReading(true, ohms, errorCode, raw);
        return true;
    }

    /// <summary>无效值标记：手册 U 盘 CSV 样例用 <c>--.--</c> 表示无有效读数。</summary>
    private static bool IsInvalidMarker(string field)
    {
        string text = field.Trim();
        return text.Length == 0
            || text.Contains("--", StringComparison.Ordinal)
            || text.Equals("OVERFLOW", StringComparison.OrdinalIgnoreCase)
            || text.Equals("OVER", StringComparison.OrdinalIgnoreCase)
            || text.Equals("INF", StringComparison.OrdinalIgnoreCase)
            || text.Equals("NAN", StringComparison.OrdinalIgnoreCase);
    }
}


/// <summary>
/// TH2690 自动返回（<c>FUNC:AUTORETURN ON</c>）13 字段帧解析器：
/// data7（下标 6）为高阻测试值，data13（下标 12）为错误码。字段数必须恰好 13，失败即拒绝。
/// </summary>
public static class Th2690AutoReturnParser
{
    public const int ExpectedFieldCount = 13;
    private const int ResistanceFieldIndex = 6;
    private const int ErrorCodeFieldIndex = 12;

    public static bool TryParse(string? frame, out Th2690MeasurementReading reading, out string? error)
    {
        reading = default;
        error = null;
        if (string.IsNullOrWhiteSpace(frame))
        {
            error = "TH2690 自动返回帧为空";
            return false;
        }
        string raw = frame.Trim();
        string[] fields = raw.Split(',', StringSplitOptions.TrimEntries);
        if (fields.Length != ExpectedFieldCount)
        {
            error = $"TH2690 自动返回字段数非法（期望 {ExpectedFieldCount}，实际 {fields.Length}）：{raw}";
            return false;
        }
        if (!int.TryParse(fields[ErrorCodeFieldIndex], NumberStyles.Integer, CultureInfo.InvariantCulture, out int errorCode))
        {
            error = $"TH2690 自动返回错误码字段非法（{fields[ErrorCodeFieldIndex]}）：{raw}";
            return false;
        }
        string resistanceField = fields[ResistanceFieldIndex];
        if (IsInvalidMarker(resistanceField))
        {
            reading = new Th2690MeasurementReading(false, 0, errorCode, raw);
            return true;
        }
        if (!double.TryParse(resistanceField, NumberStyles.Float, CultureInfo.InvariantCulture, out double ohms)
            || !double.IsFinite(ohms))
        {
            error = $"TH2690 自动返回电阻字段非法（{resistanceField}）：{raw}";
            return false;
        }
        reading = new Th2690MeasurementReading(true, ohms, errorCode, raw);
        return true;
    }

    private static bool IsInvalidMarker(string field)
    {
        string text = field.Trim();
        return text.Length == 0
            || text.Contains("--", StringComparison.Ordinal)
            || text.Equals("OVERFLOW", StringComparison.OrdinalIgnoreCase)
            || text.Equals("OVER", StringComparison.OrdinalIgnoreCase)
            || text.Equals("INF", StringComparison.OrdinalIgnoreCase)
            || text.Equals("NAN", StringComparison.OrdinalIgnoreCase);
    }
}
