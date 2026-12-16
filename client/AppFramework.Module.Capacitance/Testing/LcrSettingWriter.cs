using System.Globalization;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

/// <summary>
/// LCR 设置写入器（手册 §1.1.2~1.1.12）：每项设置先查询，读回一致则跳过；
/// 否则下发后再次查询确认，最多查询确认 3 次，仍不一致则抛出异常阻止测试。
/// </summary>
public sealed class LcrSettingWriter(InstrumentCommandAdapter adapter, TimeSpan? queryTimeout = null)
{
    private readonly InstrumentCommandAdapter _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
    private readonly TimeSpan _queryTimeout = queryTimeout ?? TimeSpan.FromSeconds(5);

    public int SkippedCount { get; private set; }
    public int WriteCount { get; private set; }

    public async Task ApplyProfileAsync(CapacitanceProfileSection profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string function = LcrMeasurementFunctions.Normalize(profile.MeasurementFunction);
        await EnsureNumberAsync("FREQ", LcrCommands.FrequencyQuery, LcrCommands.Frequency(profile.FrequencyHz),
            profile.FrequencyHz, "HZ", cancellationToken).ConfigureAwait(false);
        await EnsureNumberAsync("VOLT", LcrCommands.AcVoltageQuery, LcrCommands.AcVoltage(profile.AcVoltage),
            profile.AcVoltage, "V", cancellationToken).ConfigureAwait(false);
        await EnsureTokenAsync("FUNC:IMP", LcrCommands.FunctionQuery, LcrCommands.Function(function),
            function, static actual => LcrMeasurementFunctions.Normalize(actual), cancellationToken).ConfigureAwait(false);
        await EnsureBoolAsync("FUNC:IMP:RANG:AUTO", LcrCommands.RangeAutoQuery, LcrCommands.RangeAuto(profile.AutoRange),
            profile.AutoRange, cancellationToken).ConfigureAwait(false);
        if (!profile.AutoRange)
        {
            await EnsureNumberAsync("FUNC:IMP:RANG", LcrCommands.RangeQuery, LcrCommands.Range(profile.ManualRangeOhm),
                profile.ManualRangeOhm, "OHM", cancellationToken).ConfigureAwait(false);
        }
        await EnsureApertureAsync(profile.Aperture, cancellationToken).ConfigureAwait(false);
        await EnsureTriggerSourceAsync(profile.TriggerSource, cancellationToken).ConfigureAwait(false);
    }

    public Task EnsureBoolAsync(string name, string query, string setCommand, bool expected,
        CancellationToken cancellationToken = default) =>
        EnsureAsync(name, query, setCommand, expected ? "ON" : "OFF",
            actual => TryParseOnOff(actual, out bool value) && value == expected, cancellationToken);

    public Task EnsureApertureAsync(LcrAperture aperture, CancellationToken cancellationToken = default)
    {
        string expected = LcrCommands.ApertureToken(aperture);
        return EnsureAsync("APER", LcrCommands.ApertureQuery, LcrCommands.Aperture(aperture), expected,
            actual => string.Equals(NormalizeAperture(actual), expected, StringComparison.Ordinal), cancellationToken);
    }

    public Task EnsureTriggerSourceAsync(LcrTriggerSource source, CancellationToken cancellationToken = default)
    {
        string expected = LcrCommands.TriggerSourceToken(source);
        return EnsureAsync("TRIG:SOUR", LcrCommands.TriggerSourceQuery, LcrCommands.TriggerSource(source), expected,
            actual => string.Equals(NormalizeTriggerSource(actual), expected, StringComparison.Ordinal), cancellationToken);
    }

    public Task EnsureNumberAsync(string name, string query, string setCommand, double expected,
        string expectedDimension, CancellationToken cancellationToken = default)
    {
        string expectedText = expected.ToString("G9", CultureInfo.InvariantCulture);
        return EnsureAsync(name, query, setCommand, expectedText,
            actual => NumbersEquivalent(expected, expectedDimension, actual), cancellationToken);
    }

    public Task EnsureTokenAsync(string name, string query, string setCommand, string expected,
        Func<string, string> normalize, CancellationToken cancellationToken = default) =>
        EnsureAsync(name, query, setCommand, expected,
            actual => string.Equals(normalize(actual), normalize(expected), StringComparison.Ordinal), cancellationToken);

    private async Task EnsureAsync(string name, string query, string setCommand, string expected,
        Func<string, bool> matches, CancellationToken cancellationToken)
    {
        string? current = null;
        try
        {
            current = await _adapter.QueryAsync(query, _queryTimeout, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            // 首次查询失败无法证明配置一致，继续下发并做设置后确认。
        }

        if (current is not null && matches(current))
        {
            SkippedCount++;
            return;
        }

        await _adapter.SendAsync(setCommand, cancellationToken).ConfigureAwait(false);
        WriteCount++;
        string? last = current;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                last = await _adapter.QueryAsync(query, _queryTimeout, cancellationToken).ConfigureAwait(false);
                if (matches(last))
                {
                    return;
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception)
            {
                // 单次确认查询失败计入一次尝试，最多确认 3 次。
            }
        }
        throw new InvalidOperationException(
            $"{name} 设置后确认失败（期望 {expected}，读回 {last ?? "(无响应)"}），已查询 3 次");
    }

    public static bool NumbersEquivalent(double expected, string expectedDimension, string? actual)
    {
        if (string.IsNullOrWhiteSpace(actual)) return false;
        if (!LcrResponseParser.TryParseQuantity(actual, out double value, out string? dimension, out _)) return false;
        if (dimension is not null && !string.Equals(dimension, expectedDimension, StringComparison.Ordinal)) return false;
        double tolerance = Math.Max(1e-6, Math.Abs(expected) * 1e-4);
        return Math.Abs(value - expected) <= tolerance;
    }

    public static bool TryParseOnOff(string? actual, out bool value)
    {
        value = false;
        if (string.IsNullOrWhiteSpace(actual)) return false;
        string text = actual.Trim();
        if (text.Equals("ON", StringComparison.OrdinalIgnoreCase) || text is "1" or "+1" or "49")
        {
            value = true;
            return true;
        }
        if (text.Equals("OFF", StringComparison.OrdinalIgnoreCase) || text is "0" or "+0" or "48")
        {
            value = false;
            return true;
        }
        if (LcrResponseParser.TryParseQuantity(text, out double numeric, out string? dimension, out _)
            && dimension is null)
        {
            if (Math.Abs(numeric - 1) < 1e-9) { value = true; return true; }
            if (Math.Abs(numeric) < 1e-9) { value = false; return true; }
        }
        return false;
    }

    private static string NormalizeAperture(string actual)
    {
        string token = actual.Trim().Split([',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.ToUpperInvariant() ?? string.Empty;
        return token switch
        {
            "MEDIUM" => "MED",
            _ => token
        };
    }

    private static string NormalizeTriggerSource(string actual)
    {
        string token = actual.Trim().Split([' ', '\t', ',', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.ToUpperInvariant() ?? string.Empty;
        return token switch
        {
            "INTERNAL" => "INT",
            "EXTERNAL" => "EXT",
            _ => token
        };
    }
}
