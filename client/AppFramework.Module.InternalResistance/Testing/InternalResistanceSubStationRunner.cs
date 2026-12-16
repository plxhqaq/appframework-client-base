using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InternalResistance.Instrument;
using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Testing;

/// <summary>子站执行器：配置本侧通道 → TRIG → 解析 → 判限 → NG 重测。</summary>
public sealed class InternalResistanceSubStationRunner
{
    private readonly InstrumentCommandCoordinator _coordinator;

    public InternalResistanceSubStationRunner(InstrumentCommandCoordinator coordinator)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
    }

    /// <summary>兼容已有测试与调用方持有的 SemaphoreSlim；生产依赖注入应传入共享协调器。</summary>
    public InternalResistanceSubStationRunner(SemaphoreSlim instrumentGate)
        : this(new InstrumentCommandCoordinator(instrumentGate))
    {
    }

    public async Task<InternalResistanceSubStationRunOutcome> RunAsync(
        InternalResistanceSubStation subStation,
        InternalResistanceProfileSection profile,
        IInstrumentCommandChannel instrument,
        CancellationToken cancellationToken,
        int ngRetryCount = 2,
        IInstrumentDevice? device = null)
    {
        ArgumentNullException.ThrowIfNull(subStation);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(instrument);
        if (ngRetryCount is < 0 or > 10)
        {
            throw new ArgumentOutOfRangeException(nameof(ngRetryCount));
        }

        DateTimeOffset startedAt = DateTimeOffset.Now;
        List<InternalResistanceChannelConfig> channels =
        [
            .. profile.Channels
                .Where(c => c.Enabled && c.ChannelId >= subStation.FirstChannel && c.ChannelId <= subStation.LastChannel)
                .OrderBy(c => c.ChannelId)
        ];

        if (channels.Count == 0)
        {
            return Failure(subStation, startedAt, "本侧没有启用的测量通道", channels, 0);
        }

        int attempts = 0;
        try
        {
            return await _coordinator.ExecuteAsync(device, async operationToken =>
            {
                TimeSpan timeout = TimeSpan.FromMilliseconds(profile.TriggerTimeoutMs);
                await ConfigureAsync(subStation, profile, channels, profile.ComparatorMode, instrument, operationToken).ConfigureAwait(false);

                int maximumAttempts = checked(ngRetryCount + 1);
                IReadOnlyList<InternalResistanceChannelReading> readings = [];
                for (int attempt = 1; attempt <= maximumAttempts; attempt++)
                {
                    operationToken.ThrowIfCancellationRequested();
                    attempts = attempt;
                    string raw;
                    try
                    {
                        raw = await instrument.QueryAsync(Th2518A30Commands.Trigger, timeout, operationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        AppLogger.Warn($"[{subStation.Name}] TRIG 第 {attempt}/{maximumAttempts} 次未取得响应：{ex.Message}",
                            "InternalResistance", category: LogCategory.Test);
                        throw;
                    }

                    AppLogger.Info($"[{subStation.Name}] TRIG 第 {attempt}/{maximumAttempts} 次原始响应：{raw}",
                        "InternalResistance", category: LogCategory.Test);
                    IReadOnlyDictionary<int, Th2518A30Reading> parsed = Th2518A30ResponseParser.Parse(raw);
                    readings = BuildReadings(subStation.Name, channels, parsed, raw, attempt);
                    if (readings.All(c => c.IsOk))
                    {
                        break;
                    }
                }

                InternalResistanceSubStationResult result = new(
                    subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings, attempts);
                return new InternalResistanceSubStationRunOutcome(result, null);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failure(subStation, startedAt, ex.Message, channels, attempts);
        }
    }

    private static async Task ConfigureAsync(
        InternalResistanceSubStation subStation,
        InternalResistanceProfileSection profile,
        IReadOnlyList<InternalResistanceChannelConfig> enabled,
        string? mode,
        IInstrumentCommandChannel instrument,
        CancellationToken cancellationToken)
    {
        await instrument.SendAsync(Th2518A30Commands.DisplayPageMeasure, cancellationToken).ConfigureAwait(false);
        await instrument.SendAsync(Th2518A30Commands.ComparatorOn, cancellationToken).ConfigureAwait(false);
        await instrument.SendAsync(Th2518A30Commands.ComparatorMode(mode), cancellationToken).ConfigureAwait(false);
        await instrument.SendAsync(
            profile.ForceScanMode ? Th2518A30Commands.ScanMode : Th2518A30Commands.SequentialMode,
            cancellationToken).ConfigureAwait(false);

        Dictionary<int, InternalResistanceChannelConfig> byId = enabled.ToDictionary(c => c.ChannelId);
        if (profile.ForceScanMode)
        {
            for (int channelId = subStation.FirstChannel; channelId <= subStation.LastChannel; channelId++)
            {
                if (byId.TryGetValue(channelId, out InternalResistanceChannelConfig? channel))
                {
                    await instrument.SendAsync(
                        Th2518A30Commands.ChannelLimit(channelId, mode, true, channel.UpperLimit ?? 0),
                        cancellationToken).ConfigureAwait(false);
                    await instrument.SendAsync(
                        Th2518A30Commands.ChannelLimit(channelId, mode, false, channel.LowerLimit ?? 0),
                        cancellationToken).ConfigureAwait(false);
                    await instrument.SendAsync(Th2518A30Commands.ChannelState(channelId, true), cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    await instrument.SendAsync(Th2518A30Commands.ChannelState(channelId, false), cancellationToken).ConfigureAwait(false);
                }
            }
            return;
        }

        // 非扫描模式：旧程序设置页走全局 COMP:RES:{mode}:UPP/Low，范围取本侧启用通道的并集。
        double upperLimit = enabled.Where(c => c.UpperLimit is not null).Select(c => c.UpperLimit!.Value).DefaultIfEmpty(0).Max();
        double lowerLimit = enabled.Where(c => c.LowerLimit is not null).Select(c => c.LowerLimit!.Value).DefaultIfEmpty(0).Min();
        await instrument.SendAsync(Th2518A30Commands.GlobalLimit(mode, true, upperLimit), cancellationToken).ConfigureAwait(false);
        await instrument.SendAsync(Th2518A30Commands.GlobalLimit(mode, false, lowerLimit), cancellationToken).ConfigureAwait(false);
        for (int channelId = subStation.FirstChannel; channelId <= subStation.LastChannel; channelId++)
        {
            await instrument.SendAsync(
                Th2518A30Commands.ChannelState(channelId, byId.ContainsKey(channelId)), cancellationToken).ConfigureAwait(false);
        }
    }

    private static List<InternalResistanceChannelReading> BuildReadings(
        string sideName,
        IReadOnlyList<InternalResistanceChannelConfig> channels,
        IReadOnlyDictionary<int, Th2518A30Reading> parsed,
        string rawResponse,
        int attempt)
    {
        List<InternalResistanceChannelReading> readings = [];
        foreach (InternalResistanceChannelConfig channel in channels)
        {
            if (!parsed.TryGetValue(channel.ChannelId, out Th2518A30Reading reading))
            {
                AppLogger.Warn($"[{sideName}] CH{channel.ChannelId} 第 {attempt} 次响应缺失，记 NG/0",
                    "InternalResistance", category: LogCategory.Test);
                readings.Add(new(channel.ChannelId, Label(channel), 0, channel.LowerLimit, channel.UpperLimit, false,
                    RawResponse: rawResponse));
                continue;
            }

            double compensated = Math.Abs(reading.RawValue) + channel.Compensation;
            double finalValue = compensated * channel.CorrectionK + channel.CorrectionB;
            bool inRange = (channel.LowerLimit is not { } lower || finalValue >= lower)
                        && (channel.UpperLimit is not { } upper || finalValue <= upper);
            readings.Add(new(
                channel.ChannelId,
                Label(channel),
                finalValue,
                channel.LowerLimit,
                channel.UpperLimit,
                inRange,
                reading.RawValue,
                rawResponse));
        }
        return readings;
    }

    private static InternalResistanceSubStationRunOutcome Failure(
        InternalResistanceSubStation subStation,
        DateTimeOffset startedAt,
        string error,
        IReadOnlyList<InternalResistanceChannelConfig>? channels = null,
        int attempts = 0)
    {
        List<InternalResistanceChannelReading> readings =
        [
            .. (channels ?? []).Select(c =>
                new InternalResistanceChannelReading(c.ChannelId, Label(c), 0, c.LowerLimit, c.UpperLimit, false))
        ];
        InternalResistanceSubStationResult result = new(
            subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings, attempts);
        return new InternalResistanceSubStationRunOutcome(result, error);
    }

    private static string Label(InternalResistanceChannelConfig channel)
        => !string.IsNullOrWhiteSpace(channel.DetectionPoint)
            ? $"{channel.ChannelId}({channel.DetectionPoint.Trim()})"
            : string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim();
}
