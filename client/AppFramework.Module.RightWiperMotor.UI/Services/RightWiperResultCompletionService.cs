using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Utils;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.Services;
using AppFramework.Service.Persistence;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;

namespace AppFramework.Module.RightWiperMotor.UI.Services;

public sealed class RightWiperResultCompletionService
{
    private readonly ITestResultPersistenceService _persistenceService;
    private readonly IConfigManager _configManager;
    private readonly SysSharedResources _sharedResources;
    private readonly INotificationService _notification;
    private readonly ResultUploadPayloadAssembler? _uploadAssembler;
    private readonly ResultUploadDispatcher? _uploadDispatcher;
    private readonly UploadPlanProvider? _uploadPlanProvider;
    private readonly RightWiperStatisticsService _statistics;
    private readonly RightWiperCsvWriter _csvWriter = new();

    public RightWiperResultCompletionService(
        ITestResultPersistenceService persistenceService,
        IConfigManager configManager,
        SysSharedResources sharedResources,
        INotificationService notification,
        ResultUploadPayloadAssembler? uploadAssembler,
        ResultUploadDispatcher? uploadDispatcher,
        UploadPlanProvider? uploadPlanProvider,
        RightWiperStatisticsService statistics)
    {
        _persistenceService = persistenceService;
        _configManager = configManager;
        _sharedResources = sharedResources;
        _notification = notification;
        _uploadAssembler = uploadAssembler;
        _uploadDispatcher = uploadDispatcher;
        _uploadPlanProvider = uploadPlanProvider;
        _statistics = statistics;
    }

    public async Task<PersistenceSaveResult> SaveAndUploadAsync(RightWiperContext context, RightWiperTestSnapshot snapshot)
    {
        try
        {
            return await SaveAndUploadCoreAsync(context, snapshot).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
            AppLogger.Error(
                string.Format(LanguageManager.Instance["RW_Log_SaveUploadFailed"], snapshot.StationName, ex.Message),
                ex,
                "Upload",
                category: LogCategory.Data);
            _notification.RaiseCard(
                $"SAVE|{snapshot.StationName}|{snapshot.SerialNumber}",
                AppMessageLevel.Error,
                snapshot.StationName,
                LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                    + FileSaveExceptionClassifier.LocalizedMessage(kind),
                ack: true,
                sticky: true);
            return new PersistenceSaveResult
            {
                DatabaseSaved = false,
                FileWriteOk = false,
                FileFailure = kind,
                FileMessage = FileSaveExceptionClassifier.LocalizedMessage(kind),
                SerialNumber = snapshot.SerialNumber,
            };
        }
    }

    private async Task<PersistenceSaveResult> SaveAndUploadCoreAsync(RightWiperContext context, RightWiperTestSnapshot snapshot)
    {
        if (snapshot.Completed)
        {
            _statistics.RecordResult(snapshot.StationName, snapshot.OverallOk);
        }

        IRightWiperProfileSection profile = context.ProfileSection
            ?? throw new InvalidOperationException(LanguageManager.Instance["RW_Error_NoProfile"]);
        GraphExecutionResult result = profile switch
        {
            RightWiperVisionProfileSection vision => RightWiperResultProjection.ToExecutionResult(snapshot, vision),
            RightWiperProfileSection height => RightWiperResultProjection.ToExecutionResult(snapshot, height),
            _ => throw new InvalidOperationException(LanguageManager.Instance["RW_Error_NoProfile"]),
        };
        TestResultPersistenceContext persistenceContext = new()
        {
            StationNumber = snapshot.StationNumber,
            StationName = snapshot.StationName,
            SerialNumber = snapshot.SerialNumber,
            ArchiveName = snapshot.ProfileName,
            StartedAt = snapshot.StartedAt,
            FinishedAt = snapshot.FinishedAt,
            ExecutionResult = result,
            ModuleId = snapshot.ModuleId,
            // 与老程序导出一致：测试用户取登录用户的显示名。
            OperatorName = _sharedResources.NowLoginUser?.ShowUserName ?? string.Empty,
            SavedValueDecimalPlaces = context.Profile?.EffectiveSavedValueDecimalPlaces,
        };

        PersistenceSaveResult saveResult = await Task.Run(() => _persistenceService.SaveAsync(persistenceContext)).ConfigureAwait(false);
        if (profile.EnableSingleItemFile || profile.EnableDailySummaryFile || profile.EnableStationSummaryFile)
        {
            try
            {
                string configuredRoot = string.IsNullOrWhiteSpace(profile.SummaryRoot)
                    ? _configManager.Get<SoftwareSettings>().SaveFilePath
                    : profile.SummaryRoot;
                string root = AppPathPlaceholder.Resolve(configuredRoot);
                _csvWriter.Write(snapshot, profile, root, persistenceContext.OperatorName);
            }
            catch (Exception ex)
            {
                FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
                AppLogger.Error(
                    string.Format(LanguageManager.Instance["RW_Log_CsvSaveFailed"], snapshot.StationName, ex.Message),
                    ex,
                    "Upload",
                    category: LogCategory.Data);
                saveResult = new PersistenceSaveResult
                {
                    Skipped = saveResult.Skipped,
                    DatabaseSaved = saveResult.DatabaseSaved,
                    FileWriteOk = false,
                    FileFailure = kind,
                    FileMessage = FileSaveExceptionClassifier.LocalizedMessage(kind),
                    SerialNumber = saveResult.SerialNumber,
                };
            }
        }

        if (saveResult.FileFailure is { } failure)
        {
            _notification.RaiseCard(
                $"SAVE|{snapshot.StationName}|{snapshot.SerialNumber}",
                AppMessageLevel.Error,
                snapshot.StationName,
                LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                    + (saveResult.FileMessage ?? FileSaveExceptionClassifier.LocalizedMessage(failure)),
                ack: true,
                sticky: true);
        }

        if (!saveResult.DatabaseSaved)
        {
            _notification.RaiseCard(
                $"DB_SAVE|{snapshot.StationName}|{saveResult.SerialNumber}",
                AppMessageLevel.Error,
                snapshot.StationName,
                string.Format(
                    LanguageManager.Instance["RW_DbSaveFailedSpool"],
                    saveResult.SerialNumber ?? LanguageManager.Instance["RW_None"]),
                ack: true,
                sticky: true);
        }

        if (!saveResult.DatabaseSaved || _uploadAssembler is null || _uploadDispatcher is null)
        {
            return saveResult;
        }

        UploadPlan? plan = _uploadPlanProvider?.Build(persistenceContext, result);
        TestResultUploadPayload? payload = _uploadAssembler.Assemble(persistenceContext, plan);
        if (payload is not null)
        {
            await _uploadDispatcher.DispatchAsync(payload).ConfigureAwait(false);
        }

        return saveResult;
    }
}
