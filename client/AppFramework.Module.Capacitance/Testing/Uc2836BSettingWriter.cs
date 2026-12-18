using System.Globalization;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

/// <summary>LCR 设置写入器：直接按档案下发配置命令，不做阻塞式查询确认。</summary>
public sealed class Uc2836BSettingWriter(InstrumentCommandAdapter adapter, TimeSpan? queryTimeout = null)
{
    private readonly InstrumentCommandAdapter _adapter = adapter ?? throw new ArgumentNullException(nameof(adapter));
    private readonly TimeSpan _queryTimeout = queryTimeout ?? TimeSpan.FromSeconds(5);

    public int SkippedCount { get; private set; }
    public int WriteCount { get; private set; }

    public async Task ApplyProfileAsync(CapacitanceProfileSection profile, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string function = Uc2836BMeasurementFunctions.Normalize(profile.MeasurementFunction);
        await SendAsync(Uc2836BCommands.Frequency(profile.FrequencyHz), cancellationToken).ConfigureAwait(false);
        await SendAsync(Uc2836BCommands.AcVoltage(profile.AcVoltage), cancellationToken).ConfigureAwait(false);
        await SendAsync(Uc2836BCommands.Function(function), cancellationToken).ConfigureAwait(false);
        await SendAsync(Uc2836BCommands.RangeAuto(profile.AutoRange), cancellationToken).ConfigureAwait(false);
        if (!profile.AutoRange)
            await SendAsync(Uc2836BCommands.Range(profile.ManualRangeOhm), cancellationToken).ConfigureAwait(false);
        await EnsureApertureAsync(profile.Aperture, cancellationToken).ConfigureAwait(false);
        await EnsureTriggerSourceAsync(profile.TriggerSource, cancellationToken).ConfigureAwait(false);
    }

    public Task EnsureBoolAsync(string name, string query, string setCommand, bool expected,
        CancellationToken cancellationToken = default) =>
        SendAsync(setCommand, cancellationToken);

    public Task EnsureApertureAsync(Uc2836BAperture aperture, CancellationToken cancellationToken = default) =>
        SendAsync(Uc2836BCommands.Aperture(aperture), cancellationToken);

    public Task EnsureTriggerSourceAsync(Uc2836BTriggerSource source, CancellationToken cancellationToken = default) =>
        SendAsync(Uc2836BCommands.TriggerSource(source), cancellationToken);

    public Task EnsureNumberAsync(string name, string query, string setCommand, double expected,
        string expectedDimension, CancellationToken cancellationToken = default) =>
        SendAsync(setCommand, cancellationToken);

    public Task EnsureTokenAsync(string name, string query, string setCommand, string expected,
        Func<string, string> normalize, CancellationToken cancellationToken = default) =>
        SendAsync(setCommand, cancellationToken);

    private async Task SendAsync(string command, CancellationToken cancellationToken)
    {
        await _adapter.SendAsync(command, cancellationToken).ConfigureAwait(false);
        WriteCount++;
    }

    public static bool NumbersEquivalent(double expected, string expectedDimension, string? actual)
    {
        if (string.IsNullOrWhiteSpace(actual)) return false;
        if (!Uc2836BResponseParser.TryParseQuantity(actual, out double value, out string? dimension, out _)) return false;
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
        if (Uc2836BResponseParser.TryParseQuantity(text, out double numeric, out string? dimension, out _)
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
