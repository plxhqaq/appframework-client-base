using System.Collections.Concurrent;
using System.Diagnostics;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

/// <summary>
/// LCR 串口引擎：按手册结构化参数走查询/跳过/下发/三次确认，再逐通道 TRIG + FETC?，
/// 解析「DATA A,DATA B,状态」、补偿后按框架范围串判定，不依赖仪表比较器结果。
/// </summary>
public sealed class LcrSerialEngine(ConcurrentDictionary<string, bool>? status = null) : ICapacitanceEngine
{
    public IReadOnlyList<SectionValidationError> ValidateProfile(CapacitanceProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<SectionValidationError> errors = [];
        if (!double.IsFinite(profile.FrequencyHz) || profile.FrequencyHz < 20 || profile.FrequencyHz > 200000)
            errors.Add(new("RT_Err_Frequency", nameof(profile.FrequencyHz)));
        if (!double.IsFinite(profile.AcVoltage) || profile.AcVoltage < 0.005 || profile.AcVoltage > 2)
            errors.Add(new("RT_Err_AcVoltage", nameof(profile.AcVoltage)));
        if (!LcrMeasurementFunctions.IsSupported(profile.MeasurementFunction))
            errors.Add(new("RT_Err_MeasureFunction", nameof(profile.MeasurementFunction)));
        if (!Enum.IsDefined(profile.Aperture))
            errors.Add(new("RT_Err_Aperture", nameof(profile.Aperture)));
        if (!Enum.IsDefined(profile.TriggerSource))
            errors.Add(new("RT_Err_TriggerSource", nameof(profile.TriggerSource)));
        if (!profile.AutoRange && !LcrCommands.IsValidManualRange(profile.ManualRangeOhm))
            errors.Add(new("RT_Err_ManualRange", nameof(profile.ManualRangeOhm)));
        if (!Enum.IsDefined(profile.SamplingMode))
            errors.Add(new("RT_Err_CapSamplingMode", nameof(profile.SamplingMode)));
        if (profile.SampleCount is < 1 or > 10000)
            errors.Add(new("RT_Err_CapSampleCount", nameof(profile.SampleCount)));
        if (!double.IsFinite(profile.SamplingDurationSeconds) || profile.SamplingDurationSeconds < 1
            || profile.SamplingDurationSeconds > 86400)
            errors.Add(new("RT_Err_CapSamplingDuration", nameof(profile.SamplingDurationSeconds)));
        if (!double.IsFinite(profile.SamplingIntervalSeconds) || profile.SamplingIntervalSeconds < 1
            || profile.SamplingIntervalSeconds > 86400)
            errors.Add(new("RT_Err_CapSamplingInterval", nameof(profile.SamplingIntervalSeconds)));
        if (!Enum.IsDefined(profile.Aggregation))
            errors.Add(new("RT_Err_CapAggregation", nameof(profile.Aggregation)));
        double requiredMs = Math.Ceiling(
            (profile.SamplingMode == CapacitanceSamplingMode.ByDuration
                ? profile.SamplingDurationSeconds
                : Math.Max(0, profile.SampleCount - 1) * profile.SamplingIntervalSeconds) * 1000) + 1000;
        if (requiredMs > profile.TriggerTimeoutMs)
            errors.Add(new("RT_Err_CapTimeout", nameof(profile.TriggerTimeoutMs)));
        return errors;
    }

    public IReadOnlyList<CapacitanceDebugCommand> GetDebugCommands() =>
    [
        new(LcrCommands.IdentityQuery, true),
        new(LcrCommands.FrequencyQuery, true),
        new(LcrCommands.AcVoltageQuery, true),
        new(LcrCommands.FunctionQuery, true),
        new(LcrCommands.RangeAutoQuery, true),
        new(LcrCommands.RangeQuery, true),
        new(LcrCommands.ApertureQuery, true),
        new(LcrCommands.TriggerSourceQuery, true),
        new(LcrCommands.CorrectionOpenQuery, true),
        new(LcrCommands.CorrectionShortQuery, true),
        new(LcrCommands.FetchQuery, true),
        new(LcrCommands.Trigger, false),
        new("DISP:PAGE MEAS", false),
        new(LcrCommands.CorrectionOpen, false),
        new(LcrCommands.CorrectionShort, false),
        new(LcrCommands.Abort, false)
    ];

    public async Task<CapacitanceRunResult> RunAsync(IInstrumentDevice instrument,
        CapacitanceProfileSection profile, CapacitanceSubStation subStation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);
        DateTimeOffset startedAt = DateTimeOffset.Now;
        if (!string.Equals(instrument.TypeId, HardwareDeviceTypes.LcrSerial, StringComparison.OrdinalIgnoreCase))
            return CapacitanceEngineSupport.Failure(profile, subStation,
                $"绑定仪表不是 LCR 串口仪表（{HardwareDeviceTypes.LcrSerial}），禁止触发仪器", startedAt);

        IReadOnlyList<SectionValidationError> errors = CapacitanceSectionValidator.ValidateProfile(profile, null, this);
        List<CapacitanceChannelConfig> channels = [.. profile.Channels
            .Where(c => c.Enabled && c.ChannelId >= subStation.FirstChannel && c.ChannelId <= subStation.LastChannel)
            .OrderBy(c => c.ChannelId)];
        if (errors.Count > 0 || channels.Count == 0)
            return CapacitanceEngineSupport.Failure(profile, subStation,
                "LCR 配置无效或本发站无启用测试项：" + string.Join(";", errors.Select(e => e.Key)), startedAt);

        InstrumentCommandAdapter adapter = new(instrument);
        LcrSettingWriter writer = new(adapter, TimeSpan.FromMilliseconds(Math.Clamp(profile.TriggerTimeoutMs, 1000, 5000)));
        string unit = LcrMeasurementFunctions.UnitSymbol(profile.MeasurementFunction);
        try
        {
            await writer.ApplyProfileAsync(profile, cancellationToken).ConfigureAwait(false);
            List<CapacitanceReading> readings = [];
            foreach (CapacitanceChannelConfig channel in channels)
            {
                List<double> samples = [];
                string lastRaw = string.Empty;
                TimeSpan interval = TimeSpan.FromSeconds(profile.SamplingIntervalSeconds);
                TimeSpan duration = TimeSpan.FromSeconds(profile.SamplingDurationSeconds);
                Stopwatch sampleClock = Stopwatch.StartNew();
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await adapter.SendAsync(LcrCommands.Trigger, cancellationToken).ConfigureAwait(false);
                    string raw = await adapter.QueryAsync(LcrCommands.FetchQuery,
                        TimeSpan.FromMilliseconds(profile.TriggerTimeoutMs), cancellationToken).ConfigureAwait(false);
                    lastRaw = raw;
                    AppLogger.Info(
                        $"[Capacitance] CH{channel.ChannelId} 查询「{LcrCommands.FetchQuery}」原始响应：{raw}",
                        "Capacitance",
                        category: LogCategory.Device);
                    if (!LcrResponseParser.TryParseFetch(raw, profile.MeasurementFunction, out LcrFetchResult? parsed, out string? parseError)
                        || parsed is null)
                        throw new InvalidOperationException($"CH{channel.ChannelId}: {parseError}");
                    samples.Add(parsed.PrimaryValue);

                    bool keepSampling = profile.SamplingMode == CapacitanceSamplingMode.ByCount
                        ? samples.Count < profile.SampleCount
                        : sampleClock.Elapsed < duration;
                    if (!keepSampling)
                        break;

                    TimeSpan delay = interval;
                    if (profile.SamplingMode == CapacitanceSamplingMode.ByDuration)
                    {
                        TimeSpan remaining = duration - sampleClock.Elapsed;
                        if (remaining <= TimeSpan.Zero)
                            break;
                        if (delay > remaining) delay = remaining;
                    }
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }

                double value = samples.Count == 1 ? samples[0] : Aggregate(samples, profile.Aggregation);
                double compensated = CapacitanceEngineSupport.Compensate(profile, channel, value);
                bool isOk = CapacitanceEngineSupport.InRange(channel, compensated);
                CheckNg(compensated, channel, status, $"{subStation.Name}/CH{channel.ChannelId}");
                readings.Add(new(channel.ChannelId, Label(channel), compensated, value,
                    channel.LowerLimit, channel.UpperLimit, isOk, lastRaw, Unit: unit));
            }
            return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings,
                readings.All(r => r.IsOk) ? CapacitanceOutcome.Ok : CapacitanceOutcome.Ng, readings.Count);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return CapacitanceEngineSupport.Failure(profile, subStation, ex.Message, startedAt);
        }
    }

    private static void CheckNg(double value, CapacitanceChannelConfig channel,
        ConcurrentDictionary<string, bool>? status, string key)
    {
        if (!CapacitanceEngineSupport.InRange(channel, value) && status is not null)
            status[key] = false;
    }

    private static double Aggregate(IReadOnlyList<double> samples, CapacitanceAggregationMode mode)
    {
        return mode switch
        {
            CapacitanceAggregationMode.Max => samples.Max(),
            CapacitanceAggregationMode.Min => samples.Min(),
            CapacitanceAggregationMode.Average => samples.Average(),
            CapacitanceAggregationMode.Median => Median(samples),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    private static double Median(IReadOnlyList<double> samples)
    {
        double[] sorted = [.. samples.OrderBy(v => v)];
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2d;
    }

    private static string Label(CapacitanceChannelConfig channel) =>
        string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim();
}
