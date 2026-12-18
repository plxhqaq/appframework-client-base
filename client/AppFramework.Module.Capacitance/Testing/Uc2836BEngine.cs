using System.Collections.Concurrent;
using System.Diagnostics;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

/// <summary>
/// 优策 UC2836B 引擎：按档案直接下发结构化设置，再逐通道 TRIG + FETC?，
/// 解析「DATA A,DATA B,状态」、补偿后按框架范围串判定，不依赖仪表比较器结果。
/// </summary>
public sealed class Uc2836BEngine(ConcurrentDictionary<string, bool>? status = null) : ICapacitanceEngine
{
    public IReadOnlyList<SectionValidationError> ValidateProfile(CapacitanceProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<SectionValidationError> errors = [];
        if (!double.IsFinite(profile.FrequencyHz) || profile.FrequencyHz < 20 || profile.FrequencyHz > 200000)
            errors.Add(new("RT_Err_Frequency", nameof(profile.FrequencyHz)));
        if (!double.IsFinite(profile.AcVoltage) || profile.AcVoltage < 0.005 || profile.AcVoltage > 2)
            errors.Add(new("RT_Err_AcVoltage", nameof(profile.AcVoltage)));
        if (!Uc2836BMeasurementFunctions.IsSupported(profile.MeasurementFunction))
            errors.Add(new("RT_Err_MeasureFunction", nameof(profile.MeasurementFunction)));
        if (!Enum.IsDefined(profile.Aperture))
            errors.Add(new("RT_Err_Aperture", nameof(profile.Aperture)));
        if (!Enum.IsDefined(profile.TriggerSource))
            errors.Add(new("RT_Err_TriggerSource", nameof(profile.TriggerSource)));
        if (!profile.AutoRange && !Uc2836BCommands.IsValidManualRange(profile.ManualRangeOhm))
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
        return errors;
    }

    public IReadOnlyList<CapacitanceDebugCommand> GetDebugCommands() =>
    [
        new(Uc2836BCommands.IdentityQuery, true),
        new(Uc2836BCommands.FrequencyQuery, true),
        new(Uc2836BCommands.AcVoltageQuery, true),
        new(Uc2836BCommands.FunctionQuery, true),
        new(Uc2836BCommands.RangeAutoQuery, true),
        new(Uc2836BCommands.RangeQuery, true),
        new(Uc2836BCommands.ApertureQuery, true),
        new(Uc2836BCommands.TriggerSourceQuery, true),
        new(Uc2836BCommands.CorrectionOpenQuery, true),
        new(Uc2836BCommands.CorrectionShortQuery, true),
        new(Uc2836BCommands.FetchQuery, true),
        new(Uc2836BCommands.Trigger, false),
        new("DISP:PAGE MEAS", false),
        new(Uc2836BCommands.CorrectionOpen, false),
        new(Uc2836BCommands.CorrectionShort, false),
        new(Uc2836BCommands.Abort, false)
    ];

    public async Task<CapacitanceRunResult> RunAsync(IInstrumentDevice instrument,
        CapacitanceProfileSection profile, CapacitanceSubStation subStation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);
        DateTimeOffset startedAt = DateTimeOffset.Now;
        if (!string.Equals(instrument.TypeId, HardwareDeviceTypes.UC2836B, StringComparison.OrdinalIgnoreCase))
            return CapacitanceEngineSupport.Failure(profile, subStation,
                $"绑定仪表不是优策 UC2836B（{HardwareDeviceTypes.UC2836B}），禁止触发仪器", startedAt);

        IReadOnlyList<SectionValidationError> errors = CapacitanceSectionValidator.ValidateProfile(profile, null, this);
        List<CapacitanceChannelConfig> channels = [.. profile.Channels
            .Where(c => c.Enabled)
            .OrderBy(c => c.ChannelId)];
        if (errors.Count > 0 || channels.Count == 0)
            return CapacitanceEngineSupport.Failure(profile, subStation,
                "LCR 配置无效或无启用测试项：" + string.Join(";", errors.Select(e => e.Key)), startedAt);

        InstrumentCommandAdapter adapter = new(instrument);
        Uc2836BSettingWriter writer = new(adapter, TimeSpan.FromMilliseconds(Math.Clamp(profile.TriggerTimeoutMs, 1000, 5000)));
        string unit = CapacitanceEngineSupport.DisplayUnit(profile);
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
                    await adapter.SendAsync(Uc2836BCommands.Trigger, cancellationToken).ConfigureAwait(false);
                    string raw = await adapter.QueryAsync(Uc2836BCommands.FetchQuery,
                        TimeSpan.FromMilliseconds(profile.TriggerTimeoutMs), cancellationToken).ConfigureAwait(false);
                    lastRaw = raw;
                    AppLogger.Info(
                        $"[Capacitance] CH{channel.ChannelId} 查询「{Uc2836BCommands.FetchQuery}」原始响应：{raw}",
                        "Capacitance",
                        category: LogCategory.Device);
                    if (!Uc2836BResponseParser.TryParseFetch(raw, profile.MeasurementFunction, out Uc2836BFetchResult? parsed, out string? parseError)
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
                readings.All(r => r.IsOk) ? CapacitanceOutcome.Ok : CapacitanceOutcome.Ng, readings.Count,
                DisplayUnit: unit);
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
