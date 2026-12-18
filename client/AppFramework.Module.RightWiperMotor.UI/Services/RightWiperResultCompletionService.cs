using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Internationalization;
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
    private readonly SysSharedResources? _sharedResources;
    private readonly INotificationService _notification;
    private readonly ResultUploadPayloadAssembler? _uploadAssembler;
    private readonly ResultUploadDispatcher? _uploadDispatcher;
    private readonly UploadPlanProvider? _uploadPlanProvider;
    private readonly RightWiperStatisticsService _statistics;
    private readonly RightWiperCsvWriter _csvWriter = new();

    public RightWiperResultCompletionService(
        ITestResultPersistenceService persistenceService,
        IConfigManager configManager,
        SysSharedResources? sharedResources,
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
        string operatorName = _sharedResources?.NowLoginUser?.ShowUserName ?? string.Empty;

        // 固定格式上传文件同样受全局「测试数据实时存盘」总开关控制：关闭时既不写文件，记录路径也留空。
        bool enableRealtimeSave = _configManager.Get<SoftwareSettings>().EnableRealtimeSave;
        string testFileSavePath = string.Empty;
        FileSaveFailureKind? csvFailure = null;
        string? csvFailureMessage = null;
        if (enableRealtimeSave)
        {
            try
            {
                // 先写固定格式文件，取得单件文件路径随历史记录一起入库。
                RightWiperCsvWriteResult csvResult = _csvWriter.Write(
                    snapshot, profile, operatorName, context.Profile?.EffectiveSavedValueDecimalPlaces);
                testFileSavePath = csvResult.SingleItemPath;
            }
            catch (Exception ex)
            {
                csvFailure = FileSaveExceptionClassifier.Classify(ex);
                csvFailureMessage = FileSaveExceptionClassifier.LocalizedMessage(csvFailure.Value);
                AppLogger.Error(
                    string.Format(LanguageManager.Instance["RW_Log_CsvSaveFailed"], snapshot.StationName, ex.Message),
                    ex,
                    "Upload",
                    category: LogCategory.Data);
            }
        }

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
            OperatorName = operatorName,
            SavedValueDecimalPlaces = context.Profile?.EffectiveSavedValueDecimalPlaces,
            TestFileSavePathOverride = testFileSavePath,
        };

        PersistenceSaveResult saveResult = await Task.Run(() => _persistenceService.SaveAsync(persistenceContext)).ConfigureAwait(false);
        if (csvFailure is { } csvFailureKind)
        {
            saveResult = new PersistenceSaveResult
            {
                Skipped = saveResult.Skipped,
                DatabaseSaved = saveResult.DatabaseSaved,
                FileWriteOk = false,
                FileFailure = csvFailureKind,
                FileMessage = csvFailureMessage ?? FileSaveExceptionClassifier.LocalizedMessage(csvFailureKind),
                SerialNumber = saveResult.SerialNumber,
            };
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
            // MES 上传结论除系统日志外同步到工位日志（测高/视觉共用本服务）。
            await _uploadDispatcher.DispatchAsync(
                payload,
                result => ReportMesUploadResult(context, snapshot, result)).ConfigureAwait(false);
        }

        return saveResult;
    }

    private static void ReportMesUploadResult(
        RightWiperContext context,
        RightWiperTestSnapshot snapshot,
        UploadChannelDispatchResult result)
    {
        bool isMesResult = string.Equals(result.ChannelId, UploadChannelIds.Mes, StringComparison.OrdinalIgnoreCase);
        bool isMesSendValue = string.Equals(result.ChannelId, UploadChannelIds.MesSendValue, StringComparison.OrdinalIgnoreCase);
        if (!isMesResult && !isMesSendValue)
        {
            return;
        }

        string serial = string.IsNullOrWhiteSpace(snapshot.SerialNumber)
            ? LanguageManager.Instance["RW_None"]
            : snapshot.SerialNumber;
        string message;
        if (result.Status == UploadAttemptStatus.Success)
        {
            string okKey = isMesSendValue ? "RW_Log_MesSendValueOk" : "RW_Log_MesUploadOk";
            message = string.Format(LanguageManager.Instance[okKey], serial);
        }
        else
        {
            string failedKey = isMesSendValue ? "RW_Log_MesSendValueFailed" : "RW_Log_MesUploadFailed";
            string detail = string.IsNullOrWhiteSpace(result.Message)
                ? LanguageManager.Instance["RW_None"]
                : result.Message;
            message = string.Format(LanguageManager.Instance[failedKey], serial, detail);
            if (result.RetryQueued)
            {
                message += LanguageManager.Instance["RW_Log_MesRetryQueued"];
            }
        }

        context.ReportProgress(message);
    }
}
