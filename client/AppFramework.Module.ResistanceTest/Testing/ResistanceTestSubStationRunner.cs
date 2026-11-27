using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

/// <summary>逐子站串行执行；仅限值 NG 按设置重测，Invalid 不重复触发仪器。</summary>
public sealed class ResistanceTestSubStationRunner
{
    private static readonly TimeSpan ReleaseTimeout = TimeSpan.FromSeconds(10);
    private readonly ResistanceTestDefinition _definition;
    private readonly IResistanceTestEngine _engine;
    private readonly InstrumentCommandCoordinator _coordinator;

    internal IResistanceTestEngine Engine => _engine;

    public ResistanceTestSubStationRunner(ResistanceTestDefinition definition, IResistanceTestEngine engine,
        InstrumentCommandCoordinator? coordinator = null)
    {
        _definition = definition ?? throw new ArgumentNullException(nameof(definition));
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _coordinator = coordinator ?? InstrumentCommandCoordinator.Shared;
    }

    public async Task<ResistanceTestRunResult> RunAsync(
        ResistanceTestProfileSection profile, ResistanceTestSubStation subStation, IInstrumentDevice instrument,
        CancellationToken cancellationToken = default, int ngRetryCount = 2)
    {
        DateTimeOffset startedAt = DateTimeOffset.Now;
        IReadOnlyList<SectionValidationError> errors;
        try
        {
            errors =
            [
                .. ResistanceTestSectionValidator.ValidateProfile(profile, _definition, _engine),
            ];
        }
        catch (Exception ex)
        {
            return ResistanceTestEngineSupport.Failure(profile, subStation,
                $"配置校验失败，禁止触发仪器：{ex.Message}", startedAt, outcome: ResistanceTestOutcome.Invalid);
        }
        if (errors.Count > 0)
            return ResistanceTestEngineSupport.Failure(profile, subStation,
                "配置无效，禁止触发仪器：" + string.Join(";", errors.Select(e => $"{e.Key}:{e.Member}")), startedAt);
        if (_engine.RequiresSafetyFixture && !_engine.IsSafetyFixtureConfigured)
            return ResistanceTestEngineSupport.Failure(profile, subStation,
                "未配置真实安全夹具，禁止加压测试", startedAt, outcome: ResistanceTestOutcome.Invalid);

        ResistanceTestRunResult result = ResistanceTestEngineSupport.Failure(profile, subStation, "未执行", startedAt);
        try
        {
            return await _coordinator.ExecuteAsync(instrument, async operationToken =>
            {
                bool prepared = false;
                ResistanceTestRunResult runResult = ResistanceTestEngineSupport.Failure(profile, subStation, "未执行", startedAt);
                try
                {
                    await _engine.PrepareAsync(instrument, profile, subStation, operationToken).ConfigureAwait(false);
                    prepared = true;
                    int maximumAttempts = Math.Clamp(ngRetryCount, 0, 10) + 1;
                    for (int attempt = 1; attempt <= maximumAttempts; attempt++)
                    {
                        operationToken.ThrowIfCancellationRequested();
                        runResult = await _engine.RunAsync(instrument, profile, subStation, operationToken).ConfigureAwait(false);
                        runResult = runResult with { SerialNumber = string.Empty, Attempts = attempt };
                        AppLogger.Info($"[{subStation.Name}] {_definition.ModuleId} 第 {attempt} 次：{runResult.Outcome}",
                            _definition.ModuleId, category: LogCategory.Test);
                        if (runResult.Outcome != ResistanceTestOutcome.Ng) break;
                    }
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
                            AppLogger.Error($"[{subStation.Name}] {_definition.ModuleId} 仪器安全释放失败：{ex.Message}",
                                _definition.ModuleId, category: LogCategory.Device);
                            runResult = ResistanceTestEngineSupport.Failure(profile, subStation,
                                $"仪器安全释放失败：{ex.Message}", startedAt, runResult.Attempts,
                                ResistanceTestOutcome.Invalid);
                        }
                    }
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
            result = ResistanceTestEngineSupport.Failure(profile, subStation, ex.Message, startedAt,
                result.Attempts, ResistanceTestOutcome.Invalid);
        }
        return result;
    }
}
