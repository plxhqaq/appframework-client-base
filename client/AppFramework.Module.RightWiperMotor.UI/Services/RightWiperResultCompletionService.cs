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
    private readonly RightWiperCsvWriter _csvWriter = new();

    public RightWiperResultCompletionService(
        ITestResultPersistenceService persistenceService,
        IConfigManager configManager,
        SysSharedResources sharedResources,
        INotificationService notification,
        ResultUploadPayloadAssembler? uploadAssembler,
        ResultUploadDispatcher? uploadDispatcher,
        UploadPlanProvider? uploadPlanProvider)
    {
        _persistenceService = persistenceService;
        _configManager = configManager;
        _sharedResources = sharedResources;
        _notification = notification;
        _uploadAssembler = uploadAssembler;
        _uploadDispatcher = uploadDispatcher;
        _uploadPlanProvider = uploadPlanProvider;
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
            AppLogger.Error($"工位 {snapshot.StationName} 结果保存上传失败：{ex.Message}", ex, "Upload", category: LogCategory.Data);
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
        RightWiperProfileSection profile = context.ProfileSection
            ?? throw new InvalidOperationException("工位未绑定右边刷测试档案");
        GraphExecutionResult result = RightWiperResultProjection.ToExecutionResult(snapshot, profile);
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
            OperatorName = _sharedResources.NowLoginUser?.UserName ?? string.Empty,
            SavedValueDecimalPlaces = context.Profile?.EffectiveSavedValueDecimalPlaces,
        };

        PersistenceSaveResult saveResult = await Task.Run(() => _persistenceService.SaveAsync(persistenceContext)).ConfigureAwait(false);
        try
        {
            string root = AppPathPlaceholder.Resolve(_configManager.Get<SoftwareSettings>().SaveFilePath);
            _csvWriter.Write(snapshot, profile, root, persistenceContext.OperatorName);
        }
        catch (Exception ex)
        {
            FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
            AppLogger.Error($"工位 {snapshot.StationName} 固定格式 CSV 保存失败：{ex.Message}", ex, "Upload", category: LogCategory.Data);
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
                $"入库失败，数据已写入 Spool 等待自动补传 (SN={saveResult.SerialNumber ?? "无"})",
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
