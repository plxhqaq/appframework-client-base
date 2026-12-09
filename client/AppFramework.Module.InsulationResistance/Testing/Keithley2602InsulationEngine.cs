using System.Globalization;
using System.Text.RegularExpressions;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

/// <summary>Keithley 2602 TSP 命令集中表；现场调整拼写只改这里。</summary>
public static partial class Keithley2602Commands
{
    public const string Identity = "*IDN?";
    public const string SafeOff = "smua.output = smua.OUTPUT_OFF; smub.output = smub.OUTPUT_OFF";

    public static string Energize(InsulationResistanceProfileSection profile) =>
        $"{Channel(profile)}.output = {Channel(profile)}.OUTPUT_ON";

    public static string ReadSample(InsulationResistanceProfileSection profile)
    {
        string channel = Channel(profile);
        return $"local i, v = {channel}.measure.iv(); print(string.format(\"%.12g,%.12g\", i, v))";
    }

    public static string Configure(InsulationResistanceProfileSection profile)
    {
        if (profile.TestVoltage != 5) throw new InvalidOperationException("2602 测试电压必须固定为 5V");
        string channel = Channel(profile);
        return string.Join(Environment.NewLine,
            $"{channel}.reset()",
            $"{channel}.source.func = {channel}.OUTPUT_DC_VOLTS",
            $"{channel}.source.levelv = {F(profile.TestVoltage)}",
            $"{channel}.source.limiti = {F(profile.CurrentLimitA)}",
            $"{channel}.measure.autorangei = 0",
            $"{channel}.measure.rangei = {F(profile.CurrentRangeA)}",
            $"{channel}.measure.nplc = {F(profile.Nplc)}",
            $"{channel}.sense = {channel}.SENSE_LOCAL");
    }

    public static string ConnectFixture() => SafeOff;

    private static string Channel(InsulationResistanceProfileSection profile) => profile.SerialChannel switch
    {
        1 => "smua",
        2 => "smub",
        _ => throw new InvalidOperationException("2602 源表通道号仅支持 1(SMUA) 或 2(SMUB)")
    };

    private static string F(double value) => value.ToString("0.################", CultureInfo.InvariantCulture);

    [GeneratedRegex(@"([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)\s*[,; ]\s*([+-]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][+-]?\d+)?)", RegexOptions.CultureInvariant)]
    private static partial Regex SamplePair();

    public static bool TryParseSample(string? response, out double currentA, out double voltageV)
    {
        currentA = voltageV = 0;
        if (string.IsNullOrWhiteSpace(response)) return false;
        Match match = SamplePair().Match(response);
        return match.Success
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out currentA)
            && double.TryParse(match.Groups[2].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out voltageV)
            && double.IsFinite(currentA) && double.IsFinite(voltageV);
    }
}

/// <summary>2602 绝缘电阻：配置/输出/读取失败均为 Invalid/NG，所有仪器出口 SafeOff。</summary>
public sealed class Keithley2602InsulationEngine(IInsulationSafetyFixture? safetyFixture = null) : IInsulationResistanceEngine
{
    public bool RequiresSafetyFixture => true;
    public bool IsSafetyFixtureConfigured => safetyFixture is not null;
    public bool RequiresSafetyConfirmation => true;
    public bool LatchesSafetyFault => true;

    public Task<bool> IsSafetyRecoveredAsync(CancellationToken cancellationToken = default) =>
        safetyFixture?.IsSafeAsync(cancellationToken) ?? Task.FromResult(false);

    public IReadOnlyList<SectionValidationError> ValidateProfile(InsulationResistanceProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        List<SectionValidationError> errors = [];
        if (profile.TestVoltage != 5) errors.Add(new("RT_Err_Fixed5V", nameof(profile.TestVoltage)));
        if (!PositiveFinite(profile.CurrentLimitA)) errors.Add(new("RT_Err_CurrentLimit", nameof(profile.CurrentLimitA)));
        if (!PositiveFinite(profile.CurrentRangeA)) errors.Add(new("RT_Err_CurrentRange", nameof(profile.CurrentRangeA)));
        if (!PositiveFinite(profile.Nplc) || profile.Nplc > 10) errors.Add(new("RT_Err_Nplc", nameof(profile.Nplc)));
        if (!NonNegativeFinite(profile.SoakSeconds)) errors.Add(new("RT_Err_Soak", nameof(profile.SoakSeconds)));
        if (!NonNegativeFinite(profile.SampleOffsetSeconds)) errors.Add(new("RT_Err_SampleOffset", nameof(profile.SampleOffsetSeconds)));
        if (!PositiveFinite(profile.VoltageTolerancePercent) || profile.VoltageTolerancePercent > 100)
            errors.Add(new("RT_Err_VoltageTolerance", nameof(profile.VoltageTolerancePercent)));
        if (!PositiveFinite(profile.MinReportableCurrentA)) errors.Add(new("RT_Err_MinCurrent", nameof(profile.MinReportableCurrentA)));
        if (profile.MinReportableCurrentA > profile.CurrentLimitA) errors.Add(new("RT_Err_MinCurrent", nameof(profile.MinReportableCurrentA)));
        if (profile.SerialChannel is < 1 or > 2) errors.Add(new("RT_Err_SerialChannel", nameof(profile.SerialChannel)));
        return errors;
    }

    public async Task PrepareAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
        InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);
        if (safetyFixture is null || !await safetyFixture.IsSafeAsync(cancellationToken).ConfigureAwait(false))
            throw new InvalidOperationException("未配置或未确认真实绝缘安全夹具，禁止加压输出");
        try
        {
            await safetyFixture.ConnectAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            try
            {
                using CancellationTokenSource cts = new(TimeSpan.FromSeconds(10));
                await safetyFixture.DisconnectAndDischargeAsync(cts.Token).WaitAsync(TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            }
            catch (Exception cleanupException)
            {
                throw new InvalidOperationException($"安全夹具连接失败：{ex.Message}；断开/放电失败：{cleanupException.Message}", ex);
            }
            throw;
        }
    }

    public Task ReleaseAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
        InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);
        return safetyFixture?.DisconnectAndDischargeAsync(cancellationToken)
            ?? throw new InvalidOperationException("未配置真实绝缘安全夹具，无法断开/放电");
    }

    public IReadOnlyList<InsulationResistanceDebugCommand> GetDebugCommands() =>
    [
        new(Keithley2602Commands.Identity, true),
        new(Keithley2602Commands.SafeOff, false),
    ];

    public async Task<InsulationResistanceRunResult> RunAsync(IInstrumentDevice instrument,
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(instrument);
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(subStation);
        DateTimeOffset startedAt = DateTimeOffset.Now;
        IReadOnlyList<SectionValidationError> errors =
        [
            .. InsulationResistanceSectionValidator.ValidateProfile(profile),
            .. ValidateProfile(profile),
        ];
        List<InsulationResistanceChannelConfig> channels = [.. profile.Channels
            .Where(c => c.Enabled && c.ChannelId >= subStation.FirstChannel && c.ChannelId <= subStation.LastChannel)
            .OrderBy(c => c.ChannelId)];
        if (errors.Count > 0 || channels.Count == 0)
            return InsulationResistanceEngineSupport.Failure(profile, subStation,
                "绝缘配置无效或本子站无启用测试项：" + string.Join(";", errors.Select(e => e.Key)), startedAt)
                with { SafetyConfirmed = false };

        if (!IsSafetyFixtureConfigured)
            return InsulationResistanceEngineSupport.Failure(profile, subStation,
                "未配置真实安全夹具，禁止加压测试", startedAt)
                with { SafetyConfirmed = false };

        InstrumentCommandAdapter adapter = new(instrument);
        string? failure = null;
        bool cancellationRequested = false;
        List<InsulationResistanceReading> readings = [];
        try
        {
            await adapter.SendAsync(Keithley2602Commands.SafeOff, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancellationRequested = true;
        }
        catch (Exception ex)
        {
            failure = $"2602 初始 SafeOff 失败：{ex.Message}";
        }

        if (failure is null)
        {
            try
            {
                await adapter.SendAsync(Keithley2602Commands.Configure(profile), cancellationToken).ConfigureAwait(false);
                if (profile.SoakSeconds > 0)
                    await Task.Delay(TimeSpan.FromSeconds(profile.SoakSeconds), cancellationToken).ConfigureAwait(false);
                await adapter.SendAsync(Keithley2602Commands.Energize(profile), cancellationToken).ConfigureAwait(false);
                foreach (InsulationResistanceChannelConfig channel in channels)
                {
                    if (profile.SampleOffsetSeconds > 0)
                        await Task.Delay(TimeSpan.FromSeconds(profile.SampleOffsetSeconds), cancellationToken).ConfigureAwait(false);
                    string raw = await adapter.QueryAsync(Keithley2602Commands.ReadSample(profile),
                        TimeSpan.FromMilliseconds(profile.TriggerTimeoutMs), cancellationToken).ConfigureAwait(false);
                    if (!Keithley2602Commands.TryParseSample(raw, out double current, out double voltage))
                        throw new InvalidOperationException($"2602 采样响应非法：{raw}");
                    double allowedVoltageDeviation = profile.TestVoltage * profile.VoltageTolerancePercent / 100;
                    if (Math.Abs(current) > profile.CurrentLimitA)
                        throw new InvalidOperationException($"2602 超过限流：{Math.Abs(current)}A > {profile.CurrentLimitA}A");
                    if (Math.Abs(voltage - profile.TestVoltage) > allowedVoltageDeviation)
                        throw new InvalidOperationException($"2602 sensed voltage 偏差超限：{voltage}V");
                    if (Math.Abs(current) < profile.MinReportableCurrentA)
                        throw new InvalidOperationException($"2602 电流低于可报告阈值：{Math.Abs(current)}A");
                    double resistance = voltage / current;
                    double compensated = InsulationResistanceEngineSupport.Compensate(profile, channel, resistance);
                    readings.Add(new(channel.ChannelId, Label(channel), compensated, resistance,
                        channel.LowerLimit, channel.UpperLimit,
                        double.IsFinite(compensated) && resistance > 0 && InsulationResistanceEngineSupport.InRange(channel, compensated),
                        raw));
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                cancellationRequested = true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
            }
        }

        try
        {
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(2));
            await adapter.SendAsync(Keithley2602Commands.SafeOff, cts.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            string safeOffError = $"2602 最终 SafeOff 失败：{ex.Message}";
            failure = failure is null ? safeOffError : $"{failure}；{safeOffError}";
        }

        if (cancellationRequested) cancellationToken.ThrowIfCancellationRequested();
        if (failure is not null)
        {
            return InsulationResistanceEngineSupport.Failure(profile, subStation, failure, startedAt, readings.Count,
                InsulationResistanceOutcome.Invalid) with
            {
                SafetyConfirmed = false,
                Readings = readings.Count == channels.Count
                    ? [.. readings.Select(r => r with { IsOk = false, Error = failure })]
                    : InsulationResistanceEngineSupport.FailureReadings(profile, subStation, failure)
            };
        }
        return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings,
            readings.All(r => r.IsOk) ? InsulationResistanceOutcome.Ok : InsulationResistanceOutcome.Ng, readings.Count);
    }

    private static bool PositiveFinite(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;

    private static string Label(InsulationResistanceChannelConfig channel) =>
        string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim();
}
