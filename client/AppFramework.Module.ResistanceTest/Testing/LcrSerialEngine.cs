using AppFramework.Hardware.Instrument;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

/// <summary>LCR 串口引擎：档案 SetupCommands 逐条下发，QueryCommand 只解析首个电容值。</summary>
public sealed class LcrSerialEngine : IResistanceTestEngine
{
    public async Task<ResistanceTestRunResult> RunAsync(IInstrumentDevice instrument,
        ResistanceTestProfileSection profile, ResistanceTestSubStation subStation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);
        DateTimeOffset startedAt = DateTimeOffset.Now;
        IReadOnlyList<SectionValidationError> errors = ResistanceTestSectionValidator.ValidateProfile(profile);
        List<ResistanceTestChannelConfig> channels = [.. profile.Channels
            .Where(c => c.Enabled && c.ChannelId >= subStation.FirstChannel && c.ChannelId <= subStation.LastChannel)
            .OrderBy(c => c.ChannelId)];
        if (errors.Count > 0 || channels.Count == 0)
            return ResistanceTestEngineSupport.Failure(profile, subStation,
                "LCR 配置无效或本子站无启用测试项：" + string.Join(";", errors.Select(e => e.Key)), startedAt);

        try
        {
            InstrumentCommandAdapter adapter = new(instrument);
            foreach (string command in profile.SetupCommands.Where(c => !string.IsNullOrWhiteSpace(c)))
                await adapter.SendAsync(command.Trim(), cancellationToken).ConfigureAwait(false);
            string raw = await adapter.QueryAsync(profile.QueryCommand.Trim(),
                TimeSpan.FromMilliseconds(profile.TriggerTimeoutMs), cancellationToken).ConfigureAwait(false);
            if (!LcrResponseParser.TryParseFarads(raw, out double farads, out string? parseError))
                return ResistanceTestEngineSupport.Failure(profile, subStation,
                    parseError ?? "LCR 响应非法", startedAt, 1, ResistanceTestOutcome.Invalid) with
                {
                    Readings = [.. channels.Select(c => new ResistanceTestReading(c.ChannelId,
                        string.IsNullOrWhiteSpace(c.Label) ? $"CH{c.ChannelId}" : c.Label.Trim(),
                        null, farads, c.LowerLimit, c.UpperLimit, false, raw, parseError))]
                };

            List<ResistanceTestReading> readings = [.. channels.Select(c =>
            {
                double value = ResistanceTestEngineSupport.Compensate(profile, c, farads);
                return new ResistanceTestReading(c.ChannelId,
                    string.IsNullOrWhiteSpace(c.Label) ? $"CH{c.ChannelId}" : c.Label.Trim(),
                    value, farads, c.LowerLimit, c.UpperLimit,
                    double.IsFinite(value) && value >= 0 && ResistanceTestEngineSupport.InRange(c, value), raw);
            })];
            return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings,
                readings.All(r => r.IsOk) ? ResistanceTestOutcome.Ok : ResistanceTestOutcome.Ng, 1);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ResistanceTestEngineSupport.Failure(profile, subStation, $"LCR 通信失败：{ex.Message}", startedAt);
        }
    }
}
