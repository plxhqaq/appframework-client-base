using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

/// <summary>逐子站串行执行测试；按照档案配置的 NG 重测次数在测试内自动重测，全部结束后才返回最终结果。</summary>
public sealed class CapacitanceSubStationRunner
{
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan SafetyReleaseTimeout = TimeSpan.FromSeconds(2);
    private readonly CapacitanceDefinition _definition;
    private readonly ICapacitanceEngine _engine;
    private readonly InstrumentCommandCoordinator _coordinator;
    private volatile bool _isSafetyFaulted;
    private volatile string? _safetyFault;

    internal ICapacitanceEngine Engine => _engine;

    public CapacitanceSubStationRunner(CapacitanceDefinition definition, ICapacitanceEngine engine,
        InstrumentCommandCoordinator? coordinator = null)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _coordinator = coordinator ?? InstrumentCommandCoordinator.Shared;
    }

    public bool IsSafetyFaulted => _isSafetyFaulted;
    public string? SafetyFault => _safetyFault;

    public async Task<bool> ResetSafetyFaultAsync(CapacitanceProfileSection profile,
        IInstrumentDevice instrument, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(instrument);
        if (!IsSafetyFaulted) return true;
        return await _coordinator.ExecuteAsync(instrument, async operationToken =>
        {
            if (!await _engine.IsSafetyRecoveredAsync(profile, operationToken).ConfigureAwait(false)) return false;
            _safetyFault = null;
            _isSafetyFaulted = false;
            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    public async Task<CapacitanceRunResult> RunAsync(
        CapacitanceProfileSection profile, CapacitanceSubStation subStation, IInstrumentDevice instrument,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset startedAt = DateTimeOffset.Now;
        bool requiresSafetyConfirmation = _engine.RequiresSafetyConfirmation;
        IReadOnlyList<SectionValidationError> errors;
        try
        {
            errors =
            [
                .. CapacitanceSectionValidator.ValidateProfile(profile, _definition, _engine),
            ];
        }
        catch (Exception ex)
        {
            return Failure(profile, subStation,
                $"配置校验失败，禁止触发仪器：{ex.Message}", startedAt, requiresSafetyConfirmation);
        }
        if (errors.Count > 0)
            return Failure(profile, subStation,
                "配置无效，禁止触发仪器：" + string.Join(";", errors.Select(e => $"{e.Key}:{e.Member}")),
                startedAt, requiresSafetyConfirmation);
        requiresSafetyConfirmation = _engine.RequiresSafetyConfirmationFor(profile);
        if (IsSafetyFaulted)
            return Failure(profile, subStation,
                "安全故障已锁存，禁止后续测试：" + SafetyFault, startedAt, safetyConfirmed: false);
        if (_engine.RequiresSafetyFixtureFor(profile) && !_engine.IsSafetyFixtureConfiguredFor(profile))
            return Failure(profile, subStation,
                "未配置真实安全夹具，禁止加压测试", startedAt, safetyConfirmed: false);

        CapacitanceRunResult result = CapacitanceEngineSupport.Failure(profile, subStation, "未执行", startedAt);
        int lastAttempt = 0;
        try
        {
            return await _coordinator.ExecuteAsync(instrument, async operationToken =>
            {
                if (IsSafetyFaulted)
                    return Failure(profile, subStation,
                        "安全故障已锁存，禁止后续测试：" + SafetyFault, startedAt, safetyConfirmed: false);
                CapacitanceRunResult runResult = CapacitanceEngineSupport.Failure(profile, subStation, "未执行", startedAt);
                int maximumAttempts = Math.Clamp(profile.NgRetryCount, 0, 10) + 1;
                for (int attempt = 1; attempt <= maximumAttempts; attempt++)
                {
                    lastAttempt = attempt;
                    operationToken.ThrowIfCancellationRequested();
                    runResult = await RunAttemptAsync(profile, subStation, instrument, startedAt, attempt,
                        requiresSafetyConfirmation, operationToken).ConfigureAwait(false);
                    AppLogger.Info($"[{subStation.Name}] {_definition.ModuleId} 第 {attempt}/{maximumAttempts} 次：{runResult.Outcome}",
                        _definition.ModuleId, category: LogCategory.Test);
                    if (requiresSafetyConfirmation && !runResult.SafetyConfirmed && _engine.LatchesSafetyFaultFor(profile))
                        LatchSafetyFault(runResult.Error ?? "安全确认失败");
                    if (runResult.Outcome != CapacitanceOutcome.Ng || !runResult.SafetyConfirmed || IsSafetyFaulted) break;
                }
                return runResult;
            }, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (requiresSafetyConfirmation && _engine.LatchesSafetyFaultFor(profile))
                LatchSafetyFault(ex.Message);
            result = Failure(profile, subStation, ex.Message, startedAt, requiresSafetyConfirmation, lastAttempt);
        }
        return result;
    }

    private async Task<CapacitanceRunResult> RunAttemptAsync(
        CapacitanceProfileSection profile, CapacitanceSubStation subStation, IInstrumentDevice instrument,
        DateTimeOffset startedAt, int attempt, bool requiresSafetyConfirmation, CancellationToken operationToken)
    {
        bool prepared = false;
        CapacitanceRunResult result = CapacitanceEngineSupport.Failure(profile, subStation, "未执行", startedAt);
        try
        {
            await _engine.PrepareAsync(instrument, profile, subStation, operationToken).ConfigureAwait(false);
            prepared = true;
            result = await _engine.RunAsync(instrument, profile, subStation, operationToken).ConfigureAwait(false);
            result = result with { SerialNumber = string.Empty, Attempts = attempt };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            result = Failure(profile, subStation, ex.Message, startedAt, requiresSafetyConfirmation, attempt);
        }
        finally
        {
            if (prepared)
            {
                TimeSpan timeout = requiresSafetyConfirmation ? SafetyReleaseTimeout : ReleaseTimeout;
                try
                {
                    using CancellationTokenSource cts = new(timeout);
                    await _engine.ReleaseAsync(instrument, profile, subStation, cts.Token)
                        .WaitAsync(timeout, cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    string reason = ex is TimeoutException || (ex is OperationCanceledException && !operationToken.IsCancellationRequested)
                        ? "仪器安全释放超时"
                        : ex.Message;
                    AppLogger.Error($"[{subStation.Name}] {_definition.ModuleId} 仪器安全释放失败：{reason}",
                        _definition.ModuleId, category: LogCategory.Device);
                    if (requiresSafetyConfirmation) LatchSafetyFault(reason);
                    string releaseError = $"仪器安全释放失败：{reason}";
                    result = result with
                    {
                        Outcome = CapacitanceOutcome.Invalid,
                        SafetyConfirmed = requiresSafetyConfirmation ? false : result.SafetyConfirmed,
                        Error = string.IsNullOrWhiteSpace(result.Error) ? releaseError : $"{result.Error}；{releaseError}"
                    };
                }
            }
        }
        return result;
    }

    private void LatchSafetyFault(string message)
    {
        _safetyFault = string.IsNullOrWhiteSpace(message) ? "未知安全故障" : message;
        _isSafetyFaulted = true;
    }

    private CapacitanceRunResult Failure(CapacitanceProfileSection profile,
        CapacitanceSubStation subStation, string error, DateTimeOffset startedAt,
        bool safetyConfirmed, int attempts = 0) =>
        CapacitanceEngineSupport.Failure(profile, subStation, error, startedAt, attempts)
            with { SafetyConfirmed = safetyConfirmed };
}
