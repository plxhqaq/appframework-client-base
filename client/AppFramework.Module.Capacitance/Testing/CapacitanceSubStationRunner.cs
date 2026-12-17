using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

/// <summary>逐子站串行执行测试；按照档案配置的 NG 重测次数在测试内自动重测，全部结束后才返回最终结果。</summary>
public sealed class CapacitanceSubStationRunner
{
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(10);
    private readonly CapacitanceDefinition _definition;
    private readonly ICapacitanceEngine _engine;
    private readonly InstrumentCommandCoordinator _coordinator;

    internal ICapacitanceEngine Engine => _engine;

    public CapacitanceSubStationRunner(CapacitanceDefinition definition, ICapacitanceEngine engine,
        InstrumentCommandCoordinator? coordinator = null)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _coordinator = coordinator ?? InstrumentCommandCoordinator.Shared;
    }

    public async Task<CapacitanceRunResult> RunAsync(
        CapacitanceProfileSection profile, CapacitanceSubStation subStation, IInstrumentDevice instrument,
        CancellationToken cancellationToken = default)
    {
        DateTimeOffset startedAt = DateTimeOffset.Now;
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
                $"配置校验失败，禁止触发仪器：{ex.Message}", startedAt);
        }
        if (errors.Count > 0)
            return Failure(profile, subStation,
                "配置无效，禁止触发仪器：" + string.Join(";", errors.Select(e => $"{e.Key}:{e.Member}")),
                startedAt);

        CapacitanceRunResult result = CapacitanceEngineSupport.Failure(profile, subStation, "未执行", startedAt);
        int lastAttempt = 0;
        try
        {
            return await _coordinator.ExecuteAsync(instrument, async operationToken =>
            {
                CapacitanceRunResult runResult = CapacitanceEngineSupport.Failure(profile, subStation, "未执行", startedAt);
                int maximumAttempts = Math.Clamp(profile.NgRetryCount, 0, 10) + 1;
                for (int attempt = 1; attempt <= maximumAttempts; attempt++)
                {
                    lastAttempt = attempt;
                    operationToken.ThrowIfCancellationRequested();
                    runResult = await RunAttemptAsync(profile, subStation, instrument, startedAt, attempt,
                        operationToken).ConfigureAwait(false);
                    AppLogger.Info($"[{subStation.Name}] {_definition.ModuleId} 第 {attempt}/{maximumAttempts} 次：{runResult.Outcome}",
                        _definition.ModuleId, category: LogCategory.Test);
                    if (runResult.Outcome != CapacitanceOutcome.Ng) break;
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
            result = Failure(profile, subStation, ex.Message, startedAt, lastAttempt);
        }
        return result;
    }

    private async Task<CapacitanceRunResult> RunAttemptAsync(
        CapacitanceProfileSection profile, CapacitanceSubStation subStation, IInstrumentDevice instrument,
        DateTimeOffset startedAt, int attempt, CancellationToken operationToken)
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
            result = Failure(profile, subStation, ex.Message, startedAt, attempt);
        }
        finally
        {
            if (prepared)
            {
                try
                {
                    using CancellationTokenSource cts = new(ReleaseTimeout);
                    await _engine.ReleaseAsync(instrument, profile, subStation, cts.Token)
                        .WaitAsync(ReleaseTimeout, cts.Token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    string reason = ex is TimeoutException || (ex is OperationCanceledException && !operationToken.IsCancellationRequested)
                        ? "仪器安全释放超时"
                        : ex.Message;
                    AppLogger.Error($"[{subStation.Name}] {_definition.ModuleId} 仪器安全释放失败：{reason}",
                        _definition.ModuleId, category: LogCategory.Device);
                    string releaseError = $"仪器安全释放失败：{reason}";
                    result = result with
                    {
                        Outcome = CapacitanceOutcome.Invalid,
                        Error = string.IsNullOrWhiteSpace(result.Error) ? releaseError : $"{result.Error}；{releaseError}"
                    };
                }
            }
        }
        return result;
    }

    private static CapacitanceRunResult Failure(CapacitanceProfileSection profile,
        CapacitanceSubStation subStation, string error, DateTimeOffset startedAt, int attempts = 0) =>
        CapacitanceEngineSupport.Failure(profile, subStation, error, startedAt, attempts);
}
