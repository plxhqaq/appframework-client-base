using System.Globalization;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

/// <summary>
/// TH2690 设置写入器：按档案一次性下发配置。
/// 高阻量程先于源电压写入，且仅手动量程（11）允许写自定义源电压；自动/预设档位固定 20V/200V 不写电压。
/// 手动量程且现场电压与目标不同时，写电压前关闭源与电流表、写完后按顺序重新打开；电压相同则跳过写入且不切表。
/// 测量模式随采样方式写入（时间采样=连续 CONT，次数采样=单次 SING），自动返回关闭。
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

        bool manualRange = settings.ResistanceRange == 11;
        bool writeVoltage = manualRange && !await IsSourceVoltageEqualAsync(settings.SourceVoltageV, cancellationToken).ConfigureAwait(false);
        bool cycleMeters = writeVoltage;
        if (manualRange && !writeVoltage)
        {
            SkippedCount++;
        }

        if (cycleMeters)
        {
            await SendAsync(Th2690Commands.SourceOff, cancellationToken).ConfigureAwait(false);
            await SendAsync(Th2690Commands.AmmeterOff, cancellationToken).ConfigureAwait(false);
        }

        await SendAsync(Th2690Commands.FunctionResistance, cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.CalculationMode(MapCalculation(settings.CalculationMode)), cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.GroundMode(MapGround(settings.GroundMode)), cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.CurrentLimitResistor(MapCurrentLimitResistor(settings.CurrentLimitResistor)), cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.SourceOffState(MapOffState(settings.SourceOffState)), cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.SourceRange(settings.SourceRange), cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.ResistanceRange(settings.ResistanceRange), cancellationToken).ConfigureAwait(false);
        if (writeVoltage)
        {
            await SendAsync(Th2690Commands.SourceValue(settings.SourceVoltageV), cancellationToken).ConfigureAwait(false);
        }
        await SendAsync(Th2690Commands.ResistanceSpeed(MapSpeed(settings.TestSpeed)), cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.TriggerDelay(settings.TriggerDelaySeconds), cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.SourceStartDelay(settings.SourceStartDelaySeconds), cancellationToken).ConfigureAwait(false);
        await SendAsync(
            settings.SamplingMode == Th2690SamplingMode.ByDuration
                ? Th2690Commands.MeasureModeContinuous
                : Th2690Commands.MeasureModeSingle,
            cancellationToken).ConfigureAwait(false);
        await SendAsync(Th2690Commands.AutoReturnOff, cancellationToken).ConfigureAwait(false);

        if (cycleMeters)
        {
            await SendAsync(Th2690Commands.AmmeterOn, cancellationToken).ConfigureAwait(false);
            await SendAsync(Th2690Commands.SourceOn, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<bool> IsSourceVoltageEqualAsync(double targetVolts, CancellationToken cancellationToken)
    {
        try
        {
            string current = await _adapter.QueryAsync(Th2690Commands.SourceValueQuery, _queryTimeout, cancellationToken)
                .ConfigureAwait(false);
            string expectedCommand = Th2690Commands.SourceValue(targetVolts);
            string expected = expectedCommand[(expectedCommand.LastIndexOf(' ') + 1)..];
            return ValuesEquivalent(expected, current);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    public Task EnsureAutoReturnAsync(bool enabled, CancellationToken cancellationToken = default) =>
        SendAsync(enabled ? Th2690Commands.AutoReturnOn : Th2690Commands.AutoReturnOff, cancellationToken);

    public Task EnsureAsync(string name, string query, string setCommand, string expected,
        CancellationToken cancellationToken = default) =>
        SendAsync(setCommand, cancellationToken);

    private async Task SendAsync(string command, CancellationToken cancellationToken)
    {
        await _adapter.SendAsync(command, cancellationToken).ConfigureAwait(false);
        WriteCount++;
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
