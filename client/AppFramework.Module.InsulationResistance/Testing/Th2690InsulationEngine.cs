using System.Diagnostics;
using System.Globalization;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

/// <summary>
/// TH2690 绝缘电阻手动测量引擎：设置由上下文在切换档案/重连时一次性下发，
/// 测试前仅校验并按需打开电流表/电压源，按采样模式（时间=连续、次数=单次触发）执行测量，
/// 通过 FETCH:ALL_S? 采样并按档案聚合、补偿、修正与范围串判定，结束只停止测量不关源和表。
/// </summary>
public sealed class Th2690InsulationEngine : IInsulationResistanceEngine
{
    public static string BuildProfileSignature(InsulationResistanceProfileSection profile)
    {
        Th2690ProfileSettings s = profile.Th2690 ?? new();
        return string.Join('|',
            s.SourceVoltageV.ToString("R", CultureInfo.InvariantCulture),
            s.SourceRange,
            s.TestSpeed,
            s.ResistanceRange,
            s.CalculationMode,
            s.GroundMode,
            s.SourceOffState,
            s.CurrentLimitResistor,
            s.TriggerDelaySeconds.ToString("R", CultureInfo.InvariantCulture),
            s.SourceStartDelaySeconds.ToString("R", CultureInfo.InvariantCulture),
            s.SamplingMode);
    }

    public IReadOnlyList<SectionValidationError> ValidateProfile(InsulationResistanceProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<SectionValidationError> errors = [];
        if (profile.ChannelCount != 1 || profile.Channels.Count != 1 || profile.Channels[0].ChannelId != 1 || !profile.Channels[0].Enabled)
        {
            errors.Add(new("RT_Err_Th2690SingleChannel", nameof(profile.Channels)));
            return errors;
        }
        Th2690ProfileSettings? settings = profile.Th2690;
        if (settings is null)
        {
            errors.Add(new("RT_Err_Th2690Settings", "Th2690"));
            return errors;
        }
        double voltage = settings.SourceVoltageV;
        if (!PositiveFinite(voltage) || voltage > 1000)
            errors.Add(new("RT_Err_Th2690Voltage", nameof(settings.SourceVoltageV)));
        if (settings.SourceRange is < 1 or > 2)
            errors.Add(new("RT_Err_Th2690SourceRange", nameof(settings.SourceRange)));
        if (!Enum.IsDefined(settings.TestSpeed))
            errors.Add(new("RT_Err_Th2690Speed", nameof(settings.TestSpeed)));
        if (settings.ResistanceRange is < 1 or > 11)
            errors.Add(new("RT_Err_Th2690Range", nameof(settings.ResistanceRange)));
        if (!Enum.IsDefined(settings.CalculationMode))
            errors.Add(new("RT_Err_Th2690Mode", nameof(settings.CalculationMode)));
        if (!Enum.IsDefined(settings.GroundMode))
            errors.Add(new("RT_Err_Th2690Ground", nameof(settings.GroundMode)));
        if (!Enum.IsDefined(settings.SourceOffState))
            errors.Add(new("RT_Err_Th2690OffState", nameof(settings.SourceOffState)));
        if (!Enum.IsDefined(settings.CurrentLimitResistor))
            errors.Add(new("RT_Err_Th2690CurrentLimit", nameof(settings.CurrentLimitResistor)));
        if (!NonNegativeFinite(settings.TriggerDelaySeconds) || settings.TriggerDelaySeconds > 3600)
            errors.Add(new("RT_Err_Th2690TriggerDelay", nameof(settings.TriggerDelaySeconds)));
        if (!NonNegativeFinite(settings.SourceStartDelaySeconds) || settings.SourceStartDelaySeconds > 3600)
            errors.Add(new("RT_Err_Th2690SourceDelay", nameof(settings.SourceStartDelaySeconds)));
        if (!Enum.IsDefined(settings.SamplingMode))
            errors.Add(new("RT_Err_Th2690SamplingMode", nameof(settings.SamplingMode)));
        if (settings.SampleCount is < 1 or > 10000)
            errors.Add(new("RT_Err_Th2690SampleCount", nameof(settings.SampleCount)));
        if (!PositiveFinite(settings.SamplingDurationSeconds) || settings.SamplingDurationSeconds < 1
            || !double.IsFinite(settings.SamplingDurationSeconds) || settings.SamplingDurationSeconds > 86400)
            errors.Add(new("RT_Err_Th2690SamplingDuration", nameof(settings.SamplingDurationSeconds)));
        if (!PositiveFinite(settings.SamplingIntervalSeconds) || settings.SamplingIntervalSeconds < 1
            || !double.IsFinite(settings.SamplingIntervalSeconds) || settings.SamplingIntervalSeconds > 86400)
            errors.Add(new("RT_Err_Th2690SamplingInterval", nameof(settings.SamplingIntervalSeconds)));
        if (!Enum.IsDefined(settings.Aggregation))
            errors.Add(new("RT_Err_Th2690Aggregation", nameof(settings.Aggregation)));
        return errors;
    }

    public IReadOnlyList<InsulationResistanceDebugCommand> GetDebugCommands() =>
    [
        new(Th2690Commands.IdentityQuery, true),
        new(Th2690Commands.FunctionQuery, true),
        new(Th2690Commands.SourceFunctionQuery, true),
        new(Th2690Commands.AmmeterFunctionQuery, true),
        new(Th2690Commands.AutoReturnQuery, true),
        new(Th2690Commands.MeasureModeQuery, true),
        new(Th2690Commands.InterlockQuery, true),
        new(Th2690Commands.SourceRangeQuery, true),
        new(Th2690Commands.SourceValueQuery, true),
        new(Th2690Commands.SourceOffStateQuery, true),
        new(Th2690Commands.GroundModeQuery, true),
        new(Th2690Commands.CurrentLimitResistorQuery, true),
        new(Th2690Commands.ResistanceRangeQuery, true),
        new(Th2690Commands.ResistanceSpeedQuery, true),
        new(Th2690Commands.CalculationModeQuery, true),
        new(Th2690Commands.TriggerDelayQuery, true),
        new(Th2690Commands.SourceStartDelayQuery, true),
        new(Th2690Commands.FetchTimeQuery, true),
        new(Th2690Commands.FetchResistanceQuery, true),
        new(Th2690Commands.FetchAllWithStatusQuery, true),
        new(Th2690Commands.Stop, false),
        new(Th2690Commands.SourceOff, false),
        new(Th2690Commands.AmmeterOff, false),
        new(Th2690Commands.AutoReturnOff, false),
        new(Th2690Commands.ClearError, false)
    ];

    public async Task<InsulationResistanceRunResult> RunAsync(IInstrumentDevice instrument,
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);

        DateTimeOffset startedAt = DateTimeOffset.Now;
        if (!string.Equals(instrument.TypeId, HardwareDeviceTypes.TH2690, StringComparison.OrdinalIgnoreCase))
            return Failure(profile, subStation, "绑定仪表不是 TH2690，禁止触发仪器", startedAt);

        IReadOnlyList<SectionValidationError> errors =
        [
            .. InsulationResistanceSectionValidator.ValidateProfile(profile),
            .. ValidateProfile(profile)
        ];
        if (errors.Count > 0)
            return Failure(profile, subStation,
                "TH2690 配置无效：" + string.Join(";", errors.Select(e => e.Key)), startedAt);

        Th2690ProfileSettings settings = profile.Th2690!;
        InsulationResistanceChannelConfig channel = profile.Channels[0];

        InstrumentCommandAdapter adapter = new(instrument);
        List<double> samples = [];
        string? lastRaw = null;
        string? parseError = null;
        string? instrumentError = null;
        string? invalidReason = null;
        string? failureMessage = null;
        TimeSpan queryTimeout = TimeSpan.FromMilliseconds(Math.Max(1000, profile.TriggerTimeoutMs));
        bool stopNeeded = false;

        try
        {
            await EnsureMeterOnAsync(adapter, Th2690Commands.AmmeterOn, Th2690Commands.AmmeterFunctionQuery,
                queryTimeout, cancellationToken).ConfigureAwait(false);
            await EnsureMeterOnAsync(adapter, Th2690Commands.SourceOn, Th2690Commands.SourceFunctionQuery,
                queryTimeout, cancellationToken).ConfigureAwait(false);

            double settleSeconds = Math.Max(0, settings.TriggerDelaySeconds) + Math.Max(0, settings.SourceStartDelaySeconds);
            TimeSpan interval = TimeSpan.FromSeconds(settings.SamplingIntervalSeconds);
            TimeSpan duration = TimeSpan.FromSeconds(settings.SamplingDurationSeconds);

            async Task<bool> ReadSampleAsync()
            {
                string raw = await adapter.QueryAsync(Th2690Commands.FetchAllWithStatusQuery, queryTimeout, cancellationToken)
                    .ConfigureAwait(false);
                lastRaw = raw;
                if (!TryParseReading(raw, out Th2690MeasurementReading reading, out string? parse))
                {
                    parseError = parse ?? "TH2690 测量响应解析失败";
                    return false;
                }
                if (reading.ErrorCode != 0)
                {
                    instrumentError = $"TH2690 仪器错误码 {reading.ErrorCode}：{raw}";
                    return false;
                }
                if (!reading.HasValue)
                {
                    invalidReason = $"TH2690 无有效电阻读数（超量程或无效标记）：{raw}";
                    return false;
                }
                samples.Add(reading.ResistanceOhms);
                return true;
            }

            if (settings.SamplingMode == Th2690SamplingMode.ByCount)
            {
                for (int i = 0; i < settings.SampleCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    stopNeeded = true;
                    await adapter.SendAsync(Th2690Commands.Run, cancellationToken).ConfigureAwait(false);
                    if (settleSeconds > 0)
                        await Task.Delay(TimeSpan.FromSeconds(settleSeconds), cancellationToken).ConfigureAwait(false);
                    bool sampleOk = await ReadSampleAsync().ConfigureAwait(false);
                    // 单次模式需先停止本次测量，下一次 FUNC:RUN 才会触发新的测量而不是返回缓存值。
                    stopNeeded = !await SafeSendAsync(adapter, Th2690Commands.Stop).ConfigureAwait(false);
                    if (!sampleOk) break;
                    if (i < settings.SampleCount - 1 && interval > TimeSpan.Zero)
                        await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
                }
            }
            else
            {
                stopNeeded = true;
                await adapter.SendAsync(Th2690Commands.Run, cancellationToken).ConfigureAwait(false);
                if (settleSeconds > 0)
                    await Task.Delay(TimeSpan.FromSeconds(settleSeconds), cancellationToken).ConfigureAwait(false);
                Stopwatch clock = Stopwatch.StartNew();
                while (true)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!await ReadSampleAsync().ConfigureAwait(false)) break;
                    if (clock.Elapsed >= duration) break;
                    TimeSpan remaining = duration - clock.Elapsed;
                    TimeSpan delay = interval < remaining ? interval : remaining;
                    if (delay > TimeSpan.Zero)
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            failureMessage = $"TH2690 测量失败：{ex.Message}";
        }
        finally
        {
            if (stopNeeded)
                await SafeSendAsync(adapter, Th2690Commands.Stop).ConfigureAwait(false);
        }

        if (failureMessage is not null)
            return Failure(profile, subStation, failureMessage, startedAt);
        if (parseError is not null)
            return Invalid(profile, subStation, channel, lastRaw, parseError, startedAt);
        if (instrumentError is not null)
            return Invalid(profile, subStation, channel, lastRaw, instrumentError, startedAt);
        if (samples.Count == 0)
            return Invalid(profile, subStation, channel, lastRaw,
                invalidReason ?? "TH2690 未采集到有效样本", startedAt);
        if (settings.SamplingMode == Th2690SamplingMode.ByCount && samples.Count < settings.SampleCount)
            return Invalid(profile, subStation, channel, lastRaw,
                $"TH2690 采样次数不足（期望 {settings.SampleCount}，实际 {samples.Count}）", startedAt);

        double aggregated = Aggregate(samples, settings.Aggregation);
        double finalValue = InsulationResistanceEngineSupport.Compensate(profile, channel, aggregated);
        bool isOk = InsulationResistanceEngineSupport.InRange(channel, finalValue);
        InsulationResistanceReading result = new(
            channel.ChannelId,
            string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim(),
            finalValue,
            aggregated,
            channel.LowerLimit,
            channel.UpperLimit,
            isOk,
            lastRaw);
        return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, [result],
            isOk ? InsulationResistanceOutcome.Ok : InsulationResistanceOutcome.Ng, 1,
            DisplayUnit: InsulationResistanceUnits.Normalize(profile.DisplayUnit));
    }

    public async Task ReleaseAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
        InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
    {
        InstrumentCommandAdapter adapter = new(instrument);
        await SafeSendAsync(adapter, Th2690Commands.Stop, cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureMeterOnAsync(InstrumentCommandAdapter adapter, string onCommand, string queryCommand,
        TimeSpan timeout, CancellationToken cancellationToken)
    {
        bool isOn = false;
        try
        {
            string response = await adapter.QueryAsync(queryCommand, timeout, cancellationToken).ConfigureAwait(false);
            isOn = Th2690SettingWriter.ValuesEquivalent("ON", response);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            isOn = false;
        }
        if (!isOn)
            await adapter.SendAsync(onCommand, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<bool> SafeSendAsync(InstrumentCommandAdapter adapter, string command,
        CancellationToken cancellationToken = default)
    {
        try
        {
            await adapter.SendAsync(command, cancellationToken).ConfigureAwait(false);
            return true;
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

    private static bool TryParseReading(string? raw, out Th2690MeasurementReading reading, out string? error)
    {
        if (Th2690MeasurementParser.TryParse(raw, out reading, out error))
            return true;
        if (Th2690AutoReturnParser.TryParse(raw, out reading, out _))
        {
            error = null;
            return true;
        }
        return false;
    }

    private static double Aggregate(IReadOnlyList<double> samples, Th2690AggregationMode mode)
    {
        return mode switch
        {
            Th2690AggregationMode.Max => samples.Max(),
            Th2690AggregationMode.Min => samples.Min(),
            Th2690AggregationMode.Average => samples.Average(),
            Th2690AggregationMode.Median => Median(samples),
            _ => throw new ArgumentOutOfRangeException(nameof(mode))
        };
    }

    private static double Median(IReadOnlyList<double> samples)
    {
        double[] sorted = [.. samples.OrderBy(v => v)];
        int mid = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[mid] : (sorted[mid - 1] + sorted[mid]) / 2d;
    }

    private static InsulationResistanceRunResult Failure(
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation, string error, DateTimeOffset startedAt) =>
        InsulationResistanceEngineSupport.Failure(profile, subStation, error, startedAt);

    private static InsulationResistanceRunResult Invalid(
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
        InsulationResistanceChannelConfig channel, string? raw, string error, DateTimeOffset startedAt) =>
        new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now,
            [new(channel.ChannelId,
                string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim(),
                null, null, channel.LowerLimit, channel.UpperLimit, false, raw, error)],
            InsulationResistanceOutcome.Invalid, 1, error,
            InsulationResistanceUnits.Normalize(profile.DisplayUnit));

    private static bool PositiveFinite(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;
}
