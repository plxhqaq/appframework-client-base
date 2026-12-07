using System.Collections.Concurrent;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

/// <summary>通用串口 LCR；逐路 *TRG，严格按测试项补偿/限值判定。</summary>
public sealed class LcrSerialEngine(ConcurrentDictionary<string, bool>? status = null) : IResistanceTestEngine
{
    public IReadOnlyList<SectionValidationError> ValidateProfile(ResistanceTestProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<SectionValidationError> errors = [];
        if (profile.FrequencyHz is <= 0 or > 1_000_000) errors.Add(new("RT_Err_Frequency", nameof(profile.FrequencyHz)));
        if (!FinitePositive(profile.AcVoltage)) errors.Add(new("RT_Err_AcVoltage", nameof(profile.AcVoltage)));
        if (profile.MeasurementFunction is not ("Cp" or "Cs" or "Lp" or "Ls" or "Z" or "D" or "Q"))
            errors.Add(new("RT_Err_MeasurementFunction", nameof(profile.MeasurementFunction)));
        if (string.IsNullOrWhiteSpace(profile.QueryCommand)) errors.Add(new("RT_Err_QueryCommand", nameof(profile.QueryCommand)));
        if (profile.QueryCommand.Contains('\r') || profile.QueryCommand.Contains('\n') || profile.QueryCommand.Contains(';'))
            errors.Add(new("RT_Err_QueryCommand", nameof(profile.QueryCommand)));
        if (profile.SetupCommands.Any(c => string.IsNullOrWhiteSpace(c) || c.Contains('\r') || c.Contains('\n') || c.Contains(';')))
            errors.Add(new("RT_Err_SetupCommands", nameof(profile.SetupCommands)));
        foreach (ResistanceTestChannelConfig channel in profile.Channels.Where(c => c.Enabled))
        {
            if (channel.LowerLimit is < 0 || channel.UpperLimit is < 0)
                errors.Add(new("RT_Err_Limits", $"CH{channel.ChannelId}"));
        }
        return errors;
    }

    public IReadOnlyList<ResistanceTestDebugCommand> GetDebugCommands() =>
    [
        new(identityCommand(), true),
        new("*TRG; *OPC?", true),
        new(offCommand(), false),
    ];

    public async Task<ResistanceTestRunResult> RunAsync(IInstrumentDevice instrument,
        ResistanceTestProfileSection profile, ResistanceTestSubStation subStation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);
        DateTimeOffset startedAt = DateTimeOffset.Now;
        IReadOnlyList<SectionValidationError> errors =
        [
            .. ResistanceTestSectionValidator.ValidateProfile(profile),
            .. ValidateProfile(profile),
        ];
        List<ResistanceTestChannelConfig> channels = [.. profile.Channels
            .Where(c => c.Enabled && c.ChannelId >= subStation.FirstChannel && c.ChannelId <= subStation.LastChannel)
            .OrderBy(c => c.ChannelId)];
        if (errors.Count > 0 || channels.Count == 0)
            return ResistanceTestEngineSupport.Failure(profile, subStation,
                "LCR 配置无效或本子站无启用测试项：" + string.Join(";", errors.Select(e => e.Key)), startedAt);

        InstrumentCommandAdapter adapter = new(instrument);
        try
        {
            foreach (string command in profile.SetupCommands)
                await adapter.SendAsync(command.Trim(), cancellationToken).ConfigureAwait(false);
            List<ResistanceTestReading> readings = [];
            foreach (ResistanceTestChannelConfig channel in channels)
            {
                await adapter.SendAsync($"CHAN{channel.ChannelId}", cancellationToken).ConfigureAwait(false);
                await adapter.SendAsync("*TRG", cancellationToken).ConfigureAwait(false);
                string raw = await adapter.QueryAsync(profile.QueryCommand.Trim(),
                    TimeSpan.FromMilliseconds(profile.TriggerTimeoutMs), cancellationToken).ConfigureAwait(false);
                AppFramework.Core.LogHelper.AppLogger.Info(
                    $"[Capacitance] CH{channel.ChannelId} 查询「{profile.QueryCommand.Trim()}」原始响应：{raw}",
                    "Capacitance",
                    category: AppFramework.Core.LogHelper.Model.LogCategory.Device);
                if (!LcrResponseParser.TryParseFarads(raw, out double value, out string? parseError))
                    throw new InvalidOperationException(parseError);
                double compensated = ResistanceTestEngineSupport.Compensate(profile, channel, value);
                bool isOk = ResistanceTestEngineSupport.InRange(channel, compensated);
                CheckNg(compensated, channel, status, $"{subStation.Name}/CH{channel.ChannelId}");
                readings.Add(new(channel.ChannelId, Label(channel), compensated, value,
                    channel.LowerLimit, channel.UpperLimit, isOk, raw));
            }
            return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings,
                readings.All(r => r.IsOk) ? ResistanceTestOutcome.Ok : ResistanceTestOutcome.Ng, readings.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ResistanceTestEngineSupport.Failure(profile, subStation, ex.Message, startedAt);
        }
    }

    private static void CheckNg(double value, ResistanceTestChannelConfig channel,
        ConcurrentDictionary<string, bool>? status, string key)
    {
        if (!ResistanceTestEngineSupport.InRange(channel, value) && status is not null)
            status[key] = false;
    }

    private static string identityCommand() => "*IDN?";
    private static string offCommand() => string.Join(Environment.NewLine,
        "VOLTage:AC:LEVel 0",
        "FUNCtion:IMPEDANCE CP");
    private static string Label(ResistanceTestChannelConfig channel) =>
        string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim();
    private static bool FinitePositive(double value) => double.IsFinite(value) && value > 0;
}
