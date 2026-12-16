using System.Collections.Concurrent;
using System.Diagnostics;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

/// <summary>
/// TH2690 绝缘电阻自动测量引擎：设置经查询/跳过/下发/三次确认写入器落盘，
/// 开启自动返回后受控加压并采集 13 字段帧，按档案聚合、补偿、修正与范围串判定；
/// 收尾始终关闭源、电流表与自动返回，安全失败由执行器锁存并阻断结果就绪。
/// </summary>
public sealed class Th2690InsulationEngine : IInsulationResistanceEngine
{
    private readonly ConcurrentDictionary<string, IInstrumentDevice> _drivenDevices = new(StringComparer.OrdinalIgnoreCase);

    public bool RequiresSafetyConfirmation => true;
    public bool LatchesSafetyFault => true;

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
        int expectedSourceRange = voltage <= 20 ? 1 : 2;
        if (settings.SourceRange != expectedSourceRange || settings.SourceRange is < 1 or > 2)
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
        if (settings.SourceRange == 2 && settings.SourceOffState == Th2690SourceOffState.HighImpedance)
            errors.Add(new("RT_Err_Th2690HighImpedanceRange", nameof(settings.SourceOffState)));
        if (!Enum.IsDefined(settings.CurrentLimitResistor))
            errors.Add(new("RT_Err_Th2690CurrentLimit", nameof(settings.CurrentLimitResistor)));
        if (!NonNegativeFinite(settings.TriggerDelaySeconds) || settings.TriggerDelaySeconds > 3600)
            errors.Add(new("RT_Err_Th2690TriggerDelay", nameof(settings.TriggerDelaySeconds)));
        if (!NonNegativeFinite(settings.SourceStartDelaySeconds) || settings.SourceStartDelaySeconds > 3600)
            errors.Add(new("RT_Err_Th2690SourceDelay", nameof(settings.SourceStartDelaySeconds)));
        if (settings.SourceRange == 2 && !settings.InterlockConfirmed)
            errors.Add(new("RT_Err_Th2690Interlock", nameof(settings.InterlockConfirmed)));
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
        if (!Enum.IsDefined(settings.CorrectionMode))
            errors.Add(new("RT_Err_Th2690CorrectionMode", nameof(settings.CorrectionMode)));
        if (!double.IsFinite(settings.CorrectionK) || !double.IsFinite(settings.CorrectionB))
            errors.Add(new("RT_Err_Th2690Correction", nameof(settings.CorrectionK)));

        double requiredMs = Math.Ceiling((settings.TriggerDelaySeconds + settings.SourceStartDelaySeconds) * 1000)
            + (settings.SamplingMode == Th2690SamplingMode.ByDuration
                ? Math.Ceiling(settings.SamplingDurationSeconds * 1000)
                : 0) + 1000;
        if (profile.TriggerTimeoutMs < requiredMs)
            errors.Add(new("RT_Err_Th2690Timeout", nameof(profile.TriggerTimeoutMs)));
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
            return Unavailable(profile, subStation, "绑定仪表不是 TH2690，禁止触发仪器", startedAt);
        if (instrument is not ITh2690AutoReturnDevice device)
            return Unavailable(profile, subStation, "绑定仪表不是 TH2690 驱动实例，禁止触发仪器", startedAt);

        IReadOnlyList<SectionValidationError> errors =
        [
            .. InsulationResistanceSectionValidator.ValidateProfile(profile),
            .. ValidateProfile(profile)
        ];
        if (errors.Count > 0)
            return Unavailable(profile, subStation,
                "TH2690 配置无效，禁止加压：" + string.Join(";", errors.Select(e => e.Key)), startedAt);

        Th2690ProfileSettings settings = profile.Th2690!;
        InsulationResistanceChannelConfig channel = profile.Channels[0];
        _drivenDevices[instrument.Name] = instrument;

        InstrumentCommandAdapter adapter = new(instrument);
        Th2690SettingWriter writer = new(adapter, TimeSpan.FromMilliseconds(Math.Clamp(profile.TriggerTimeoutMs, 1000, 5000)));
        try
        {
            await writer.ApplyProfileAsync(settings, cancellationToken).ConfigureAwait(false);
            await writer.EnsureAutoReturnAsync(true, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            string message = $"TH2690 设置写入/确认失败：{ex.Message}";
            try
            {
                using CancellationTokenSource stopCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                stopCts.CancelAfter(TimeSpan.FromSeconds(2));
                await device.ExecuteControlledSafetyStopAsync(stopCts.Token).ConfigureAwait(false);
            }
            catch (Exception stopEx)
            {
                return Unavailable(profile, subStation, $"{message}；安全停止失败：{stopEx.Message}", startedAt);
            }
            return InsulationResistanceEngineSupport.Failure(profile, subStation, message, startedAt, outcome: InsulationResistanceOutcome.Ng);
        }

        List<double> samples = [];
        TimeSpan interval = TimeSpan.FromSeconds(settings.SamplingIntervalSeconds);
        Stopwatch sampleClock = Stopwatch.StartNew();
        TimeSpan? lastAccepted = null;
        string? instrumentError = null;
        string? parseError = null;
        string? invalidReason = null;

        bool OnFrame(string raw)
        {
            if (!Th2690AutoReturnParser.TryParse(raw, out Th2690MeasurementReading reading, out string? parse))
            {
                parseError = parse ?? "TH2690 自动返回帧解析失败";
                return true;
            }
            if (reading.ErrorCode != 0)
            {
                instrumentError = $"TH2690 仪器错误码 {reading.ErrorCode}：{raw}";
                return true;
            }
            if (!reading.HasValue)
            {
                invalidReason = $"TH2690 无有效电阻读数（超量程或无效标记）：{raw}";
                return false;
            }
            TimeSpan now = sampleClock.Elapsed;
            if (lastAccepted is null || now - lastAccepted.Value >= interval)
            {
                samples.Add(reading.ResistanceOhms);
                lastAccepted = now;
            }
            if (settings.SamplingMode == Th2690SamplingMode.ByCount && samples.Count >= settings.SampleCount)
                return true;
            return false;
        }

        double settleSeconds = settings.TriggerDelaySeconds + settings.SourceStartDelaySeconds;
        TimeSpan maxDuration = settings.SamplingMode == Th2690SamplingMode.ByDuration
            ? TimeSpan.FromSeconds(settleSeconds + settings.SamplingDurationSeconds)
            : TimeSpan.FromMilliseconds(Math.Max(1, profile.TriggerTimeoutMs));
        if (settings.SamplingMode == Th2690SamplingMode.ByCount
            && maxDuration < TimeSpan.FromSeconds(settleSeconds))
            maxDuration = TimeSpan.FromSeconds(settleSeconds);

        Th2690AutoReturnOutcome outcome;
        try
        {
            outcome = await device.ExecuteAutoReturnMeasurementAsync(new Th2690AutoReturnRequest(
                settings.TriggerDelaySeconds,
                settings.SourceStartDelaySeconds,
                InterlockRequired: settings.SourceRange == 2,
                maxDuration), OnFrame, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Unavailable(profile, subStation, $"TH2690 测量失败：{ex.Message}", startedAt);
        }

        if (parseError is not null)
            return Invalid(profile, subStation, channel, outcome.RawFrames.FirstOrDefault(), parseError, startedAt);
        if (instrumentError is not null)
            return Invalid(profile, subStation, channel, outcome.RawFrames.FirstOrDefault(), instrumentError, startedAt);
        if (samples.Count == 0)
            return Invalid(profile, subStation, channel, outcome.RawFrames.FirstOrDefault(),
                invalidReason ?? "TH2690 未采集到有效样本（超时或窗口内无有效读数）", startedAt);
        if (settings.SamplingMode == Th2690SamplingMode.ByCount && samples.Count < settings.SampleCount)
            return Invalid(profile, subStation, channel, outcome.RawFrames.LastOrDefault(),
                $"TH2690 采样次数不足（期望 {settings.SampleCount}，实际 {samples.Count}）", startedAt);

        double aggregated = Aggregate(samples, settings.Aggregation);
        double compensated = InsulationResistanceEngineSupport.Compensate(profile, channel, aggregated);
        double finalValue = ApplyCorrection(settings, compensated);
        bool isOk = InsulationResistanceEngineSupport.InRange(channel, finalValue);
        InsulationResistanceReading result = new(
            channel.ChannelId,
            string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim(),
            finalValue,
            aggregated,
            channel.LowerLimit,
            channel.UpperLimit,
            isOk,
            outcome.RawFrames.LastOrDefault());
        return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, [result],
            isOk ? InsulationResistanceOutcome.Ok : InsulationResistanceOutcome.Ng, 1);
    }

    public Task ReleaseAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
        InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
    {
        if (instrument is not ITh2690AutoReturnDevice device) return Task.CompletedTask;
        return ReleaseCoreAsync(device, cancellationToken);

        static async Task ReleaseCoreAsync(ITh2690AutoReturnDevice device, CancellationToken ct)
        {
            await device.ExecuteControlledSafetyStopAsync(ct).ConfigureAwait(false);
            try
            {
                await device.SendAsync(Th2690Commands.AutoReturnOff, ct).ConfigureAwait(false);
            }
            catch (ArgumentException)
            {
                // 测试替身未暴露配置命令时忽略；真实驱动已加入白名单。
            }
        }
    }

    public async Task<bool> IsSafetyRecoveredAsync(InsulationResistanceProfileSection profile, CancellationToken cancellationToken = default)
    {
        foreach (IInstrumentDevice device in _drivenDevices.Values)
        {
            try
            {
                string state = await device.QueryAsync(Th2690Commands.SourceFunctionQuery, cancellationToken).ConfigureAwait(false);
                if (!state.Trim().Equals("OFF", StringComparison.OrdinalIgnoreCase)
                    && !state.Trim().Equals("0", StringComparison.Ordinal))
                    return false;
            }
            catch (Exception)
            {
                return false;
            }
        }
        return true;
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

    private static double ApplyCorrection(Th2690ProfileSettings settings, double value) => settings.CorrectionMode switch
    {
        InsulationCorrectionMode.None => value,
        InsulationCorrectionMode.Offset => value + settings.CorrectionB,
        InsulationCorrectionMode.Scale => value * settings.CorrectionK,
        InsulationCorrectionMode.Linear => value * settings.CorrectionK + settings.CorrectionB,
        _ => throw new ArgumentOutOfRangeException(nameof(settings))
    };

    private static InsulationResistanceRunResult Unavailable(
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation, string error, DateTimeOffset startedAt) =>
        InsulationResistanceEngineSupport.Failure(profile, subStation, error, startedAt) with { SafetyConfirmed = false };

    private static InsulationResistanceRunResult Invalid(
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
        InsulationResistanceChannelConfig channel, string? raw, string error, DateTimeOffset startedAt) =>
        new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now,
            [new(channel.ChannelId,
                string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim(),
                null, null, channel.LowerLimit, channel.UpperLimit, false, raw, error)],
            InsulationResistanceOutcome.Invalid, 1, error);

    private static bool PositiveFinite(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;
}
