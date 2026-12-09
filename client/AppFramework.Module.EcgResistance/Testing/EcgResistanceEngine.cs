using AppFramework.Hardware.Instrument;
using AppFramework.Module.EcgResistance.Models;

namespace AppFramework.Module.EcgResistance.Testing;

/// <summary>ECG 使用 TH2518A-30 采集，但上下限与补偿一律由软件判定。</summary>
public sealed class EcgResistanceEngine : IEcgResistanceEngine
{
    public IReadOnlyList<SectionValidationError> ValidateProfile(EcgResistanceProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return [];
    }

    public IReadOnlyList<EcgResistanceDebugCommand> GetDebugCommands() =>
    [
        new(Th2518A30Commands.Identity, true),
        new(Th2518A30Commands.Trigger, true),
    ];

    public async Task<EcgResistanceRunResult> RunAsync(IInstrumentDevice instrument,
        EcgResistanceProfileSection profile, EcgResistanceSubStation subStation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);
        DateTimeOffset startedAt = DateTimeOffset.Now;
        IReadOnlyList<SectionValidationError> errors =
        [
            .. EcgResistanceSectionValidator.ValidateProfile(profile),
            .. ValidateProfile(profile),
        ];
        List<EcgResistanceChannelConfig> channels = [.. profile.Channels
            .Where(c => c.Enabled && c.ChannelId >= subStation.FirstChannel && c.ChannelId <= subStation.LastChannel)
            .OrderBy(c => c.ChannelId)];
        if (errors.Count > 0 || channels.Count == 0)
            return EcgResistanceEngineSupport.Failure(profile, subStation,
                "ECG 配置无效或本子站无启用测试项：" + string.Join(";", errors.Select(e => e.Key)), startedAt);

        try
        {
            InstrumentCommandAdapter adapter = new(instrument);
            await adapter.SendAsync(Th2518A30Commands.DisplayPageMeasure, cancellationToken).ConfigureAwait(false);
            await adapter.SendAsync(Th2518A30Commands.ComparatorOn, cancellationToken).ConfigureAwait(false);
            await adapter.SendAsync(Th2518A30Commands.ComparatorMode("ABS"), cancellationToken).ConfigureAwait(false);
            await adapter.SendAsync(Th2518A30Commands.ScanMode, cancellationToken).ConfigureAwait(false);
            HashSet<int> enabledIds = [.. channels.Select(c => c.ChannelId)];
            foreach (EcgResistanceChannelConfig channel in channels)
            {
                await adapter.SendAsync(Th2518A30Commands.ChannelLimit(channel.ChannelId, "ABS", true,
                    channel.UpperLimit ?? 0), cancellationToken).ConfigureAwait(false);
                await adapter.SendAsync(Th2518A30Commands.ChannelLimit(channel.ChannelId, "ABS", false,
                    channel.LowerLimit ?? 0), cancellationToken).ConfigureAwait(false);
            }

            // 扫描模式会保留其它通道旧状态，必须逐个复位 16 路，避免上一工位通道混入本轮。
            for (int channelId = 1; channelId <= EcgResistanceSectionValidator.PhysicalChannelCount; channelId++)
            {
                await adapter.SendAsync(Th2518A30Commands.ChannelState(channelId, enabledIds.Contains(channelId)),
                    cancellationToken).ConfigureAwait(false);
            }

            string raw = await adapter.QueryAsync(Th2518A30Commands.Trigger,
                TimeSpan.FromMilliseconds(profile.TriggerTimeoutMs), cancellationToken).ConfigureAwait(false);
            AppFramework.Core.LogHelper.AppLogger.Info(
                $"[EcgResistance] TRIG 原始响应：{raw}",
                "EcgResistance",
                category: AppFramework.Core.LogHelper.Model.LogCategory.Device);
            IReadOnlyDictionary<int, Th2518A30Reading> parsed = Th2518A30ResponseParser.Parse(raw);
            List<EcgResistanceReading> readings = [.. channels.Select(c =>
            {
                if (!parsed.TryGetValue(c.ChannelId, out Th2518A30Reading reading))
                    return new EcgResistanceReading(c.ChannelId, Label(c), null, null, c.LowerLimit, c.UpperLimit, false, raw, "响应缺失");
                double compensated = EcgResistanceEngineSupport.Compensate(profile, c, Math.Abs(reading.RawValue));
                return new EcgResistanceReading(c.ChannelId, Label(c), compensated, reading.RawValue,
                    c.LowerLimit, c.UpperLimit, reading.StatusOk && EcgResistanceEngineSupport.InRange(c, compensated), raw);
            })];
            return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings,
                readings.All(r => r.IsOk) ? EcgResistanceOutcome.Ok : EcgResistanceOutcome.Ng, 1);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return EcgResistanceEngineSupport.Failure(profile, subStation, $"ECG 通信失败：{ex.Message}", startedAt);
        }
    }

    private static string Label(EcgResistanceChannelConfig channel) =>
        string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim();
}
