using System.Collections.Concurrent;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

/// <summary>
/// TH2690 绝缘电阻自动测量引擎。
/// <para>
/// 加压与测量全部委托 <see cref="Th2690Device.ExecuteMeasurementAsync"/> 的受控序列：
/// 通用命令白名单仍然拒绝 <c>FUNC:SRC ON</c> / <c>FUNC:AMMET ON</c> / <c>FUNC:RUN</c>，
/// 调试页与自由命令无法加压。安全停止未全部生效时返回 <c>SafetyConfirmed=false</c>，
/// 由执行器锁存安全故障并阻断 PLC 结果就绪。
/// </para>
/// <para>
/// 解析按手册字段顺序实现，但手册<b>未给出 SCPI 回包样例</b>；解析失败、超量程、
/// 错误码非 0、时间戳未更新一律判 Invalid，绝不伪造合格。
/// </para>
/// </summary>
public sealed class Th2690InsulationEngine : IInsulationResistanceEngine
{
    private readonly ConcurrentDictionary<string, Th2690Device> _drivenDevices = new(StringComparer.OrdinalIgnoreCase);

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

        Th2690ProfileSettings settings = profile.Th2690;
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

        double requiredMs = Math.Ceiling((settings.TriggerDelaySeconds + settings.SourceStartDelaySeconds) * 1000) + 1000;
        if (profile.TriggerTimeoutMs < requiredMs)
            errors.Add(new("RT_Err_Th2690Timeout", nameof(profile.TriggerTimeoutMs)));
        return errors;
    }

    public IReadOnlyList<InsulationResistanceDebugCommand> GetDebugCommands() =>
    [
        new(Th2690Commands.IdentityQuery, true),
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
        new(Th2690Commands.FetchTimeQuery, true),
        new(Th2690Commands.FetchResistanceQuery, true),
        new(Th2690Commands.Stop, false),
        new(Th2690Commands.SourceOff, false),
        new(Th2690Commands.AmmeterOff, false),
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
        if (profile.EngineKind != InsulationResistanceEngineKind.Th2690)
            throw new InvalidOperationException("TH2690 引擎只能执行 TH2690 档案");
        if (!string.Equals(instrument.TypeId, HardwareDeviceTypes.TH2690, StringComparison.OrdinalIgnoreCase))
            return Unavailable(profile, subStation, "绑定仪表不是 TH2690，禁止触发仪器", startedAt);
        if (instrument is not Th2690Device device)
            return Unavailable(profile, subStation, "绑定仪表不是 TH2690 驱动实例，禁止触发仪器", startedAt);

        IReadOnlyList<SectionValidationError> errors =
        [
            .. InsulationResistanceSectionValidator.ValidateProfile(profile),
            .. ValidateProfile(profile)
        ];
        if (errors.Count > 0)
        {
            return Unavailable(profile, subStation,
                "TH2690 配置无效，禁止加压：" + string.Join(";", errors.Select(e => e.Key)), startedAt);
        }

        Th2690ProfileSettings settings = profile.Th2690!;
        InsulationResistanceChannelConfig channel = profile.Channels[0];
        _drivenDevices[instrument.Name] = device;

        Th2690MeasurementRequest request = new(
            settings.SourceVoltageV,
            settings.SourceRange,
            MapOffState(settings.SourceOffState),
            MapGround(settings.GroundMode),
            MapCurrentLimitResistor(settings.CurrentLimitResistor),
            settings.ResistanceRange,
            MapSpeed(settings.TestSpeed),
            MapCalculation(settings.CalculationMode),
            settings.TriggerDelaySeconds,
            settings.SourceStartDelaySeconds,
            InterlockRequired: settings.SourceRange == 2);

        Th2690MeasurementOutcome outcome;
        try
        {
            outcome = await device.ExecuteMeasurementAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            // 含「测量后安全停止未全部生效」：必须让执行器锁存安全故障并阻断 PLC 结果就绪。
            return Unavailable(profile, subStation, $"TH2690 测量失败：{ex.Message}", startedAt);
        }

        if (!Th2690MeasurementParser.TryParse(outcome.RawResponse, out Th2690MeasurementReading reading, out string? parseError))
        {
            return Unavailable(profile, subStation, parseError ?? "TH2690 响应解析失败", startedAt);
        }

        if (reading.ErrorCode != 0)
        {
            return Unavailable(profile, subStation,
                $"TH2690 仪器错误码 {reading.ErrorCode}（需 HAND:ERROR 清除后由人工确认）：{reading.Raw}", startedAt);
        }

        if (!string.Equals(outcome.TimeBefore?.Trim(), outcome.TimeAfter?.Trim(), StringComparison.Ordinal))
        {
            // 时间戳未更新说明 FETCH 拿到的可能是上一轮缓存值；宁可判无效也不把旧值当本轮结果。
            return Unavailable(profile, subStation,
                $"TH2690 取数前后时间戳未变化，疑似未产生新样本（前 {outcome.TimeBefore} / 后 {outcome.TimeAfter}）", startedAt);
        }

        if (!reading.HasValue)
        {
            return Invalid(profile, subStation, channel, reading.Raw,
                "TH2690 无有效电阻读数（超量程或无效标记），不得判为合格", startedAt);
        }

        double compensated = InsulationResistanceEngineSupport.Compensate(profile, channel, reading.ResistanceOhms);
        bool isOk = InsulationResistanceEngineSupport.InRange(channel, compensated);
        InsulationResistanceReading result = new(
            channel.ChannelId,
            string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim(),
            compensated,
            reading.ResistanceOhms,
            channel.LowerLimit,
            channel.UpperLimit,
            isOk,
            reading.Raw);
        return new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now, [result],
            isOk ? InsulationResistanceOutcome.Ok : InsulationResistanceOutcome.Ng, 1);
    }

    /// <summary>释放阶段再执行一次受控安全停止（幂等），覆盖配置后未加压就退出的路径。</summary>
    public Task ReleaseAsync(IInstrumentDevice instrument, InsulationResistanceProfileSection profile,
        InsulationResistanceSubStation subStation, CancellationToken cancellationToken = default)
        => instrument is Th2690Device device
            ? device.ExecuteControlledSafetyStopAsync(cancellationToken)
            : Task.CompletedTask;

    /// <summary>
    /// 安全恢复判定：本引擎驱动过的所有 TH2690 都必须确认源已关闭。
    /// 任一台无法确认（断线/超时）即视为未恢复，保持安全故障锁存。
    /// </summary>
    public async Task<bool> IsSafetyRecoveredAsync(InsulationResistanceProfileSection profile, CancellationToken cancellationToken = default)
    {
        foreach (Th2690Device device in _drivenDevices.Values)
        {
            try
            {
                string state = await device.QueryAsync(Th2690Commands.SourceFunctionQuery, cancellationToken).ConfigureAwait(false);
                if (!state.Trim().Equals("OFF", StringComparison.OrdinalIgnoreCase)
                    && !state.Trim().Equals("0", StringComparison.Ordinal))
                {
                    return false;
                }
            }
            catch (Exception)
            {
                return false;
            }
        }

        return true;
    }

    private static InsulationResistanceRunResult Unavailable(
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation, string error, DateTimeOffset startedAt) =>
        InsulationResistanceEngineSupport.Failure(profile, subStation, error, startedAt) with { SafetyConfirmed = false };

    private static InsulationResistanceRunResult Invalid(
        InsulationResistanceProfileSection profile, InsulationResistanceSubStation subStation,
        InsulationResistanceChannelConfig channel, string raw, string error, DateTimeOffset startedAt) =>
        new(subStation.Name, string.Empty, startedAt, DateTimeOffset.Now,
            [new(channel.ChannelId,
                string.IsNullOrWhiteSpace(channel.Label) ? $"CH{channel.ChannelId}" : channel.Label.Trim(),
                null, null, channel.LowerLimit, channel.UpperLimit, false, raw, error)],
            InsulationResistanceOutcome.Invalid, 1, error);

    private static string MapSpeed(Th2690TestSpeed speed) => speed switch
    {
        Th2690TestSpeed.Fast => "FAST",
        Th2690TestSpeed.Mid => "MID",
        Th2690TestSpeed.Slow => "SLOW",
        _ => throw new ArgumentOutOfRangeException(nameof(speed))
    };

    private static string MapCalculation(Th2690ResistanceCalculationMode mode) => mode switch
    {
        Th2690ResistanceCalculationMode.MeasuredVoltage => "VM",
        Th2690ResistanceCalculationMode.SourceVoltage => "VS",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static string MapGround(Th2690GroundMode mode) => mode switch
    {
        Th2690GroundMode.Common => "CCOM",
        Th2690GroundMode.Float => "FLOAT",
        _ => throw new ArgumentOutOfRangeException(nameof(mode))
    };

    private static string MapOffState(Th2690SourceOffState state) => state switch
    {
        Th2690SourceOffState.HighImpedance => "HIGHZ",
        Th2690SourceOffState.Normal => "NORMAL",
        Th2690SourceOffState.Zero => "ZERO",
        _ => throw new ArgumentOutOfRangeException(nameof(state))
    };

    private static string MapCurrentLimitResistor(Th2690CurrentLimitResistor resistor) => resistor switch
    {
        Th2690CurrentLimitResistor.High20M => "HIGH",
        Th2690CurrentLimitResistor.Zero => "ZERO",
        _ => throw new ArgumentOutOfRangeException(nameof(resistor))
    };

    private static bool PositiveFinite(double value) => double.IsFinite(value) && value > 0;
    private static bool NonNegativeFinite(double value) => double.IsFinite(value) && value >= 0;
}
