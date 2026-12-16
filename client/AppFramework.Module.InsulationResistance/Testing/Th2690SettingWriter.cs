using System.Globalization;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

/// <summary>
/// TH2690 设置写入器：每个设置先查询，读回一致则跳过；否则下发后再次查询确认，
/// 最多查询确认 3 次，仍不一致则抛出带参数名的异常阻止加压。
/// </summary>
public sealed class Th2690SettingWriter(InstrumentCommandAdapter adapter, TimeSpan? queryTimeout = null)
{
    private readonly InstrumentCommandAdapter _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
    private readonly TimeSpan _queryTimeout = queryTimeout ?? TimeSpan.FromSeconds(5);

    public int SkippedCount { get; private set; }
    public int WriteCount { get; private set; }

    public async Task ApplyProfileAsync(Th2690ProfileSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await EnsureAsync("FUNC:FUNC", Th2690Commands.FunctionQuery, Th2690Commands.FunctionResistance,
            "RES", cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SYS:MEAS:MODE", Th2690Commands.MeasureModeQuery, Th2690Commands.MeasureModeSingle,
            "SING", cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SYS:INTERLOCK", Th2690Commands.InterlockQuery, Th2690Commands.InterlockOn,
            "ON", cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SRC:GND", Th2690Commands.GroundModeQuery, Th2690Commands.GroundMode(MapGround(settings.GroundMode)),
            MapGround(settings.GroundMode), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SRC:RES", Th2690Commands.CurrentLimitResistorQuery,
            Th2690Commands.CurrentLimitResistor(MapCurrentLimitResistor(settings.CurrentLimitResistor)),
            MapCurrentLimitResistor(settings.CurrentLimitResistor), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SRC:OFFS", Th2690Commands.SourceOffStateQuery, Th2690Commands.SourceOffState(MapOffState(settings.SourceOffState)),
            MapOffState(settings.SourceOffState), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SRC:RANGE", Th2690Commands.SourceRangeQuery, Th2690Commands.SourceRange(settings.SourceRange),
            settings.SourceRange.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SRC:VALUE", Th2690Commands.SourceValueQuery, Th2690Commands.SourceValue(settings.SourceVoltageV),
            settings.SourceVoltageV.ToString("R", CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("RES:RANGE", Th2690Commands.ResistanceRangeQuery, Th2690Commands.ResistanceRange(settings.ResistanceRange),
            settings.ResistanceRange.ToString(CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("RES:SPEED", Th2690Commands.ResistanceSpeedQuery, Th2690Commands.ResistanceSpeed(MapSpeed(settings.TestSpeed)),
            MapSpeed(settings.TestSpeed), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("RES:COMP", Th2690Commands.CalculationModeQuery, Th2690Commands.CalculationMode(MapCalculation(settings.CalculationMode)),
            MapCalculation(settings.CalculationMode), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SYS:TRIG:DELAY", Th2690Commands.TriggerDelayQuery, Th2690Commands.TriggerDelay(settings.TriggerDelaySeconds),
            settings.TriggerDelaySeconds.ToString("R", CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
        await EnsureAsync("SYS:SOUR:DELAY", Th2690Commands.SourceStartDelayQuery, Th2690Commands.SourceStartDelay(settings.SourceStartDelaySeconds),
            settings.SourceStartDelaySeconds.ToString("R", CultureInfo.InvariantCulture), cancellationToken).ConfigureAwait(false);
    }

    public Task EnsureAutoReturnAsync(bool enabled, CancellationToken cancellationToken = default) =>
        EnsureAsync("FUNC:AUTORETURN", Th2690Commands.AutoReturnQuery,
            enabled ? Th2690Commands.AutoReturnOn : Th2690Commands.AutoReturnOff,
            enabled ? "ON" : "OFF", cancellationToken);

    public async Task EnsureAsync(string name, string query, string setCommand, string expected,
        CancellationToken cancellationToken = default)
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
            // 首次查询失败无法证明配置一致，继续执行下发与设置后确认。
        }

        if (current is not null && ValuesEquivalent(expected, current))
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
                if (ValuesEquivalent(expected, last))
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
                // 单次确认查询失败计入一次尝试，继续最多 3 次确认。
            }
        }
        throw new InvalidOperationException(
            $"{name} 设置后确认失败（期望 {expected}，读回 {last ?? "(无响应)"}），已查询 {3} 次");
    }

    public static bool ValuesEquivalent(string expected, string? actual)
    {
        if (string.IsNullOrWhiteSpace(actual)) return false;
        string expectedText = expected.Trim();
        string actualText = actual.Trim();
        if (double.TryParse(expectedText, NumberStyles.Float, CultureInfo.InvariantCulture, out double expectedNumber)
            && TryReadNumber(actualText, out double actualNumber))
        {
            double tolerance = Math.Max(1e-6, Math.Abs(expectedNumber) * 1e-6);
            return Math.Abs(expectedNumber - actualNumber) <= tolerance;
        }

        static bool MatchesToken(string token, string response)
        {
            if (response.Equals(token, StringComparison.OrdinalIgnoreCase)) return true;
            string[] tokens = response.Split([' ', '\t', ',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
            return tokens.Any(t => t.Equals(token, StringComparison.OrdinalIgnoreCase));
        }

        string upperExpected = expectedText.ToUpperInvariant();
        string upperActual = actualText.ToUpperInvariant();
        if (upperExpected == "ON" && upperActual == "1") return true;
        if (upperExpected == "OFF" && upperActual == "0") return true;
        if (upperExpected == "RES" && upperActual.StartsWith("RES", StringComparison.Ordinal)) return true;
        return MatchesToken(upperExpected, upperActual);
    }

    private static bool TryReadNumber(string text, out double value)
    {
        value = 0;
        int start = -1;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (char.IsDigit(c) || c == '+' || c == '-' || c == '.')
            {
                start = i;
                break;
            }
        }
        if (start < 0) return false;
        int end = start;
        while (end < text.Length && (char.IsDigit(text[end]) || text[end] is '+' or '-' or '.' or 'e' or 'E'))
            end++;
        return double.TryParse(text[start..end], NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && double.IsFinite(value);
    }

    private static string MapSpeed(Th2690TestSpeed speed) => speed switch
    {
        Th2690TestSpeed.Fast => "FAST",
        Th2690TestSpeed.Mid => "MID",
        Th2690TestSpeed.Slow => "SLOW",
        _ => throw new ArgumentOutOfRangeException(nameof(speed))
    };

    private static string MapCalculation(Th2690ResistanceCalculationMode mode) => mode switch
    {
        Th2690ResistanceCalculationMode.MeasuredVoltage => "VM",
        Th2690ResistanceCalculationMode.SourceVoltage => "VS",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static string MapGround(Th2690GroundMode mode) => mode switch
    {
        Th2690GroundMode.Common => "CCOM",
        Th2690GroundMode.Float => "FLOAT",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static string MapOffState(Th2690SourceOffState state) => state switch
    {
        Th2690SourceOffState.HighImpedance => "HIGHZ",
        Th2690SourceOffState.Normal => "NORMAL",
        Th2690SourceOffState.Zero => "ZERO",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    private static string MapCurrentLimitResistor(Th2690CurrentLimitResistor resistor) => resistor switch
    {
        Th2690CurrentLimitResistor.High20M => "HIGH",
        Th2690CurrentLimitResistor.Zero => "ZERO",
        _ => throw new ArgumentOutOfRangeException(nameof(resistor))
    };
}
