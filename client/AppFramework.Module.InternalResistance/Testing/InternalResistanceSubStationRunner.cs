using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InternalResistance.Instrument;
using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Testing;

/// <summary>子站执行器：按旧程序多通道流程切测量页→逐通道确认开启→连续4次TRIG取结果→解析判限；按档案 NG 重测次数在测试内自动重测。</summary>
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
        IInstrumentDevice? device = null)
    {
        ArgumentNullException.ThrowIfNull(subStation);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(instrument);

        DateTimeOffset startedAt = DateTimeOffset.Now;
        List<InternalResistanceChannelConfig> channels =
        [
            .. profile.Channels
                .Where(c => c.Enabled)
                .OrderBy(c => c.ChannelId)
        ];

        if (channels.Count == 0)
        {
            return Failure(subStation, startedAt, "档案没有启用的测量通道", channels, 0);
        }

        int attempts = 0;
        try
        {
            return await _coordinator.ExecuteAsync(device, async operationToken =>
            {
                TimeSpan timeout = TimeSpan.FromMilliseconds(profile.TriggerTimeoutMs);
                int maximumAttempts = Math.Clamp(profile.NgRetryCount, 0, 10) + 1;
                IReadOnlyList<InternalResistanceChannelReading> readings = [];
                for (int attempt = 1; attempt <= maximumAttempts; attempt++)
                {
                    operationToken.ThrowIfCancellationRequested();
                    await PrepareChannelsAsync(subStation, channels, instrument, timeout, operationToken).ConfigureAwait(false);
                    attempts = attempt;

                    for (int pulse = 1; pulse <= 3; pulse++)
                    {
                        operationToken.ThrowIfCancellationRequested();
                        await instrument.QueryAsync(Th2518A30Commands.Trigger, timeout, operationToken).ConfigureAwait(false);
                    }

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
                    readings = BuildReadings(subStation.Name, channels, parsed, raw);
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

    private static async Task PrepareChannelsAsync(
        InternalResistanceSubStation subStation,
        IReadOnlyList<InternalResistanceChannelConfig> enabled,
        IInstrumentCommandChannel instrument,
        TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        await instrument.SendAsync(Th2518A30Commands.DisplayPageMeasure, cancellationToken).ConfigureAwait(false);
        foreach (InternalResistanceChannelConfig channel in enabled)
        {
            string state;
            try
            {
                state = await instrument.QueryAsync(
                    Th2518A30Commands.ChannelStateQuery(channel.ChannelId),
                    timeout,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                AppLogger.Warn($"[{subStation.Name}] 查询 CH{channel.ChannelId} 通道状态失败：{ex.Message}",
                    "InternalResistance", category: LogCategory.Test);
                throw;
            }

            if (!string.Equals(state.Trim(), "1", StringComparison.Ordinal))
            {
                await instrument.SendAsync(
                    Th2518A30Commands.ChannelState(channel.ChannelId, true),
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static List<InternalResistanceChannelReading> BuildReadings(
        string sideName,
        IReadOnlyList<InternalResistanceChannelConfig> channels,
        IReadOnlyDictionary<int, Th2518A30Reading> parsed,
        string rawResponse)
    {
        List<InternalResistanceChannelReading> readings = [];
        foreach (InternalResistanceChannelConfig channel in channels)
        {
            if (!parsed.TryGetValue(channel.ChannelId, out Th2518A30Reading reading))
            {
                AppLogger.Warn($"[{sideName}] CH{channel.ChannelId} 响应缺失，记 NG/0",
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
