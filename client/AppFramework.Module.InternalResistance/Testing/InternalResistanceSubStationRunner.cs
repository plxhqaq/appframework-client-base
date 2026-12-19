using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InternalResistance.Instrument;
using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Testing;

/// <summary>子站执行器：档案选择/仪表上线时一次性写入档案设置；测试用 *TRG 查询直接取回全部通道结果，按档案 NG 重测次数在测试内自动重测。</summary>
public sealed class InternalResistanceSubStationRunner
{
    private const int PhysicalChannelCount = 16;
    private static readonly TimeSpan DefaultChannelSwitchDelay = TimeSpan.FromSeconds(1);

    private readonly InstrumentCommandCoordinator _coordinator;
    private readonly TimeSpan _channelSwitchDelay;

    public InternalResistanceSubStationRunner(InstrumentCommandCoordinator coordinator, TimeSpan? channelSwitchDelay = null)
    {
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _channelSwitchDelay = channelSwitchDelay ?? DefaultChannelSwitchDelay;
    }

    /// <summary>兼容已有测试与调用方持有的 SemaphoreSlim；生产依赖注入应传入共享协调器。</summary>
    public InternalResistanceSubStationRunner(SemaphoreSlim instrumentGate)
        : this(new InstrumentCommandCoordinator(instrumentGate))
    {
    }

    public static string BuildProfileSignature(InternalResistanceProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        string channels = string.Join(",", profile.Channels
            .OrderBy(c => c.ChannelId)
            .Select(c =>
            {
                (double low, double high)? limits = profile.ComparatorEnabled ? c.GetFirstRangeLimits() : null;
                string limitText = limits is { } limit
                    ? $"{limit.low.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}:{limit.high.ToString("R", System.Globalization.CultureInfo.InvariantCulture)}"
                    : "-";
                return $"{c.ChannelId}:{(c.Enabled ? "1" : "0")}:{c.RangeText}:{limitText}";
            }));
        return $"{profile.ComparatorMode}|{(profile.ComparatorEnabled ? "1" : "0")}|{profile.ForceScanMode}|{profile.DisplayUnit}|{channels}";
    }

    /// <summary>
    /// 把档案设置一次性写入仪表：触发源 BUS、比较器模式/开关、扫描模式及通道开关；
    /// 按物理通道 1..16 全量对账，档案中已移除/未启用的通道显式下发 OFF，避免缩容后旧通道残留开启；
    /// 开启比较器时把各启用通道范围串第一段的上下限写入对应通道供仪表显示（软件判定始终不依赖仪表结果）。
    /// 通道开关命令之间预留至少 1 秒间隔，避免仪表未及时处理上一条命令导致后开通道显示 ?chan? / 未打开。
    /// </summary>
    public async Task ApplyProfileAsync(
        InternalResistanceProfileSection profile,
        IInstrumentCommandChannel instrument,
        CancellationToken cancellationToken,
        IInstrumentDevice? device = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(instrument);

        await _coordinator.ExecuteAsync(device, async operationToken =>
        {
            await instrument.SendAsync(Th2518A30Commands.DisplayPageMeasure, operationToken).ConfigureAwait(false);
            await instrument.SendAsync(
                profile.ForceScanMode ? Th2518A30Commands.ScanMode : Th2518A30Commands.SequentialMode,
                operationToken).ConfigureAwait(false);
            await instrument.SendAsync(Th2518A30Commands.ComparatorMode(profile.ComparatorMode), operationToken).ConfigureAwait(false);
            await instrument.SendAsync(
                profile.ComparatorEnabled ? Th2518A30Commands.ComparatorOn : Th2518A30Commands.ComparatorOff,
                operationToken).ConfigureAwait(false);
            await instrument.SendAsync(Th2518A30Commands.TriggerSourceBus, operationToken).ConfigureAwait(false);

            bool firstChannel = true;
            for (int channelId = 1; channelId <= PhysicalChannelCount; channelId++)
            {
                operationToken.ThrowIfCancellationRequested();
                if (!firstChannel && _channelSwitchDelay > TimeSpan.Zero)
                {
                    await Task.Delay(_channelSwitchDelay, operationToken).ConfigureAwait(false);
                }
                firstChannel = false;

                InternalResistanceChannelConfig? channel = profile.Channels
                    .FirstOrDefault(c => c.ChannelId == channelId);
                bool enabled = channel?.Enabled == true;
                await instrument.SendAsync(
                    Th2518A30Commands.ChannelState(channelId, enabled),
                    operationToken).ConfigureAwait(false);

                if (profile.ComparatorEnabled && channel is not null && enabled && channel.GetFirstRangeLimits() is { } limits)
                {
                    await instrument.SendAsync(
                        Th2518A30Commands.ChannelLimit(channelId, profile.ComparatorMode, upper: false, limits.Low),
                        operationToken).ConfigureAwait(false);
                    await instrument.SendAsync(
                        Th2518A30Commands.ChannelLimit(channelId, profile.ComparatorMode, upper: true, limits.High),
                        operationToken).ConfigureAwait(false);
                }
            }

            AppLogger.Info(
                $"档案「{profile.ModuleId}」已写入 TH2518A-30：比较器={profile.ComparatorMode}({(profile.ComparatorEnabled ? "开" : "关")})，扫描={profile.ForceScanMode}，单位={profile.DisplayUnit}，通道={profile.Channels.Count}",
                "InternalResistance", category: LogCategory.Device);
            return true;
        }, cancellationToken).ConfigureAwait(false);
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

        string displayUnit = InternalResistanceUnits.Normalize(profile.DisplayUnit);
        DateTimeOffset startedAt = DateTimeOffset.Now;
        List<InternalResistanceChannelConfig> channels =
        [
            .. profile.Channels
                .Where(c => c.Enabled)
                .OrderBy(c => c.ChannelId)
        ];

        if (channels.Count == 0)
        {
            return Failure(subStation, startedAt, "档案没有启用的测量通道", channels, 0, displayUnit);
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
                    attempts = attempt;

                    string raw;
                    try
                    {
                        raw = await instrument.QueryAsync(Th2518A30Commands.TriggerStar, timeout, operationToken).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        AppLogger.Warn($"[{subStation.Name}] *TRG 第 {attempt}/{maximumAttempts} 次未取得响应：{ex.Message}",
                            "InternalResistance", category: LogCategory.Test);
                        throw;
                    }

                    AppLogger.Info($"[{subStation.Name}] *TRG 第 {attempt}/{maximumAttempts} 次原始响应：{raw}",
                        "InternalResistance", category: LogCategory.Test);
                    IReadOnlyDictionary<int, Th2518A30Reading> parsed = Th2518A30ResponseParser.Parse(raw);
                    readings = BuildReadings(subStation.Name, channels, parsed, raw, displayUnit);
                    if (readings.All(c => c.IsOk))
                    {
                        break;
                    }
                }

                InternalResistanceSubStationResult result = new(
                    subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings, attempts, displayUnit);
                return new InternalResistanceSubStationRunOutcome(result, null);
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Failure(subStation, startedAt, ex.Message, channels, attempts, displayUnit);
        }
    }

    private static List<InternalResistanceChannelReading> BuildReadings(
        string sideName,
        IReadOnlyList<InternalResistanceChannelConfig> channels,
        IReadOnlyDictionary<int, Th2518A30Reading> parsed,
        string rawResponse,
        string displayUnit)
    {
        List<InternalResistanceChannelReading> readings = [];
        foreach (InternalResistanceChannelConfig channel in channels)
        {
            (double? lower, double? upper) = channel.GetDisplayLimits();
            if (!parsed.TryGetValue(channel.ChannelId, out Th2518A30Reading reading))
            {
                AppLogger.Warn($"[{sideName}] CH{channel.ChannelId} 响应缺失，记 NG/0",
                    "InternalResistance", category: LogCategory.Test);
                readings.Add(new(channel.ChannelId, Label(channel), 0, lower, upper, false,
                    RawResponse: rawResponse));
                continue;
            }

            double converted = InternalResistanceUnits.ConvertFromBase(reading.RawValue, displayUnit);
            double finalValue = Math.Abs(converted) * channel.CorrectionK + channel.CorrectionB;
            bool inRange = channel.IsInRange(finalValue);
            readings.Add(new(
                channel.ChannelId,
                Label(channel),
                finalValue,
                lower,
                upper,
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
        int attempts = 0,
        string displayUnit = InternalResistanceUnits.Default)
    {
        List<InternalResistanceChannelReading> readings =
        [
            .. (channels ?? []).Select(c =>
            {
                (double? lower, double? upper) = c.GetDisplayLimits();
                return new InternalResistanceChannelReading(c.ChannelId, Label(c), 0, lower, upper, false);
            })
        ];
        InternalResistanceSubStationResult result = new(
            subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings, attempts, displayUnit);
        return new InternalResistanceSubStationRunOutcome(result, error);
    }

    private static string Label(InternalResistanceChannelConfig channel)
        => string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim();
}
