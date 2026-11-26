using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

/// <summary>逐子站串行执行；仅限值 NG 按设置重测，Invalid 不重复触发仪器。</summary>
public sealed class ResistanceTestSubStationRunner
{
    private readonly ResistanceTestDefinition _definition;
    private readonly IResistanceTestEngine _engine;
    private readonly InstrumentCommandCoordinator _coordinator;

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
        IReadOnlyList<SectionValidationError> errors = ResistanceTestSectionValidator.ValidateProfile(profile, _definition);
        if (errors.Count > 0)
            return ResistanceTestEngineSupport.Failure(profile, subStation,
                "配置无效，禁止触发仪器：" + string.Join(";", errors.Select(e => $"{e.Key}:{e.Member}")), startedAt);

        ResistanceTestRunResult result = ResistanceTestEngineSupport.Failure(profile, subStation, "未执行", startedAt);
        try
        {
            return await _coordinator.ExecuteAsync(instrument, async operationToken =>
            {
                int maximumAttempts = Math.Clamp(ngRetryCount, 0, 10) + 1;
                for (int attempt = 1; attempt <= maximumAttempts; attempt++)
                {
                    operationToken.ThrowIfCancellationRequested();
                    result = await _engine.RunAsync(instrument, profile, subStation, operationToken).ConfigureAwait(false);
                    result = result with { SerialNumber = string.Empty, Attempts = attempt };
                    AppLogger.Info($"[{subStation.Name}] {_definition.ModuleId} 第 {attempt} 次：{result.Outcome}",
                        _definition.ModuleId, category: LogCategory.Test);
                    if (result.Outcome != ResistanceTestOutcome.Ng) break;
                }
                return result;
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
