using System.Globalization;
using System.Text.RegularExpressions;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

/// <summary>Keithley 2602 TSP 命令集中表；现场调整拼写只改这里。</summary>
public static partial class Keithley2602Commands
{
    public const string Identity = "*IDN?";
    public const string SafeOff = "smua.output = smua.OUTPUT_OFF; smub.output = smub.OUTPUT_OFF";

    public static string Energize(ResistanceTestProfileSection profile) =>
        $"{Channel(profile)}.output = {Channel(profile)}.OUTPUT_ON";

    public static string ReadSample(ResistanceTestProfileSection profile)
    {
        string channel = Channel(profile);
        return $"local i, v = {channel}.measure.iv(); print(string.format(\"%.12g,%.12g\", i, v))";
    }

    public static string Configure(ResistanceTestProfileSection profile)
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

    // 2602 只有 SMUA/SMUB 两个源表通道；配置值必须真实映射到对应通道。
    private static string Channel(ResistanceTestProfileSection profile) => profile.SerialChannel switch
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
public sealed class Keithley2602InsulationEngine(IInsulationSafetyFixture? safetyFixture = null) : IResistanceTestEngine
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
                "绝缘配置无效或本子站无启用测试项：" + string.Join(";", errors.Select(e => e.Key)), startedAt);

        InstrumentCommandAdapter adapter = new(instrument);
        string? failure = null;
        List<ResistanceTestReading> readings = [];
        try
        {
            if (safetyFixture is null || !await safetyFixture.IsSafeAsync(cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("未配置或未确认真实绝缘安全夹具，禁止加压输出");
            await adapter.SendAsync(Keithley2602Commands.SafeOff, cancellationToken).ConfigureAwait(false);
            await adapter.SendAsync(Keithley2602Commands.Configure(profile), cancellationToken).ConfigureAwait(false);
            if (profile.SoakSeconds > 0)
                await Task.Delay(TimeSpan.FromSeconds(profile.SoakSeconds), cancellationToken).ConfigureAwait(false);
            await adapter.SendAsync(Keithley2602Commands.Energize(profile), cancellationToken).ConfigureAwait(false);
            foreach (ResistanceTestChannelConfig channel in channels)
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
                    throw new InvalidOperationException($"2602  sensed voltage 偏差超限：{voltage}V");
                if (Math.Abs(current) < profile.MinReportableCurrentA)
                    throw new InvalidOperationException($"2602 电流低于可报告阈值：{Math.Abs(current)}A");
                double resistance = voltage / current;
                double compensated = ResistanceTestEngineSupport.Compensate(profile, channel, resistance);
                readings.Add(new(channel.ChannelId, Label(channel), compensated, resistance,
                    channel.LowerLimit, channel.UpperLimit,
                    double.IsFinite(compensated) && resistance > 0 && ResistanceTestEngineSupport.InRange(channel, compensated),
                    raw));
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            failure = ex.Message;
        }
        finally
        {
            try
            {
                // 停机/通信失败时也必须用独立令牌尝试安全断输出，不传播原取消令牌。
                using CancellationTokenSource cts = new(TimeSpan.FromSeconds(2));
                await adapter.SendAsync(Keithley2602Commands.SafeOff, cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure ??= $"2602 SafeOff 失败：{ex.Message}";
            }
        }

        if (failure is not null)
        {
            // 保留已经取得的原始响应，同时把该轮所有测量项判为 NG。
            return ResistanceTestEngineSupport.Failure(profile, subStation, failure, startedAt, readings.Count,
                ResistanceTestOutcome.Invalid) with
            {
                Readings = readings.Count == channels.Count
                    ? [.. readings.Select(r => r with { IsOk = false, Error = failure })]
                    : ResistanceTestEngineSupport.FailureReadings(profile, subStation, failure)
            };
        }
        return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, readings,
            readings.All(r => r.IsOk) ? ResistanceTestOutcome.Ok : ResistanceTestOutcome.Ng, readings.Count);
    }

    private static string Label(ResistanceTestChannelConfig channel) =>
        string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim();
}
