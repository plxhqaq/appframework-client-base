using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.Services;
using AppFramework.Module.RightWiperMotor.UI.Services;
using AppFramework.Module.RightWiperMotor.Upload;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Models;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperUploadPipelineTests : IDisposable
{
    private readonly string _configDirectory = Path.Combine(Path.GetTempPath(), $"RightWiperUpload-{Guid.NewGuid():N}");

    [Fact]
    public void Assembler_CarriesExclusionsAndOmitsIncompleteItemsFromEveryChannel()
    {
        RightWiperProfileSection profile = new();
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            SerialNumber = "SN-UPLOAD",
            NumericResults = [profile.LoadSpeed.Judge(100)],
        };
        GraphExecutionResult result = RightWiperResultProjection.ToExecutionResult(snapshot, profile);
        TestResultPersistenceContext context = new() { ExecutionResult = result, SerialNumber = "SN-UPLOAD" };
        UploadPlan plan = RightWiperUploadContribution.Instance.BuildPlan(new(
            "RightWiperMotor", 1, "工位1", "SN-UPLOAD", "档案", DateTime.Now, result))!;

        TestResultUploadPayload payload = new ResultUploadPayloadAssembler().Assemble(context, plan)!;

        Assert.True(payload.IsChannelExcluded(UploadChannelIds.MesRelay));
        Assert.Equal(5, payload.ChannelViews!.Count);
        Assert.All(payload.ChannelViews.Values, view =>
        {
            UploadTestItem item = Assert.Single(view.Items);
            Assert.Equal(profile.LoadSpeed.TestName, item.ItemName);
            Assert.Equal("100", item.StringValue);
            Assert.Equal(100, item.Value);
            Assert.False(view.OverallOk);
        });
    }

    [Fact]
    public async Task Dispatcher_NeverInvokesExcludedRelayChannel()
    {
        Directory.CreateDirectory(_configDirectory);
        using ConfigManager config = new(new ConfigOptions { BaseDirectory = _configDirectory, EnableFileWatcher = false });
        config.Set(new SoftwareSettings { EnableResultUpload = true });
        RecordingChannel mes = new(UploadChannelIds.Mes);
        RecordingChannel relay = new(UploadChannelIds.MesRelay);
        ResultUploadDispatcher dispatcher = new([mes, relay], config);
        TestResultUploadPayload payload = new()
        {
            OverallOk = false,
            SerialNumber = "SN-UPLOAD",
            StationNumber = "1#工位",
            StationName = "工位1",
            FinishedAt = DateTimeOffset.Now,
            Items = [],
            ExcludedChannelIds = [UploadChannelIds.MesRelay],
        };

        await dispatcher.DispatchAsync(payload);

        Assert.Equal(1, mes.UploadCount);
        Assert.Equal(0, relay.UploadCount);
    }

    [Fact]
    public async Task Dispatcher_ReportsOutcomeChannelResultsToCallback()
    {
        Directory.CreateDirectory(_configDirectory);
        using ConfigManager config = new(new ConfigOptions { BaseDirectory = _configDirectory, EnableFileWatcher = false });
        config.Set(new SoftwareSettings { EnableResultUpload = true });
        OutcomeChannel mes = new(UploadChannelIds.Mes, UploadAttemptOutcome.Ok());
        OutcomeChannel sendValue = new(UploadChannelIds.MesSendValue, UploadAttemptOutcome.Reject("业务拒绝"));
        OutcomeChannel relay = new(UploadChannelIds.MesRelay, UploadAttemptOutcome.Ok());
        ResultUploadDispatcher dispatcher = new([mes, sendValue, relay], config);
        TestResultUploadPayload payload = new()
        {
            OverallOk = false,
            SerialNumber = "SN-UPLOAD",
            StationNumber = "1#工位",
            StationName = "工位1",
            FinishedAt = DateTimeOffset.Now,
            Items = [],
            ExcludedChannelIds = [UploadChannelIds.MesRelay],
        };
        List<UploadChannelDispatchResult> results = [];

        await dispatcher.DispatchAsync(payload, results.Add);

        Assert.Equal(2, results.Count);
        Assert.Contains(results, result =>
            result.ChannelId == UploadChannelIds.Mes
            && result.Status == UploadAttemptStatus.Success
            && result.Message is null
            && !result.RetryQueued);
        Assert.Contains(results, result =>
            result.ChannelId == UploadChannelIds.MesSendValue
            && result.Status == UploadAttemptStatus.Rejected
            && result.Message == "业务拒绝"
            && !result.RetryQueued);
        Assert.DoesNotContain(results, result => result.ChannelId == UploadChannelIds.MesRelay);
    }

    [Fact]
    public async Task CompletionService_ReportsMesUploadOutcomesToStationLog()
    {
        Directory.CreateDirectory(_configDirectory);
        using ConfigManager config = new(new ConfigOptions { BaseDirectory = _configDirectory, EnableFileWatcher = false });
        config.Set(new SoftwareSettings { EnableResultUpload = true, EnableRealtimeSave = false });
        RightWiperProfileSection profileSection = new();
        RightWiperContext stationContext = new(1, "工位1", "档案", new FakePlcTransport(), new FakeBoardClient())
        {
            Profile = new TestProfile
            {
                ProfileName = "档案",
                ModuleId = RightWiperContext.ModuleIdValue,
                ModuleSection = profileSection,
            },
        };
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            SerialNumber = "SN-MES",
            StartedAt = DateTime.Now.AddSeconds(-2),
            FinishedAt = DateTime.Now,
            Completed = true,
            OverallOk = true,
            NumericResults = [profileSection.LoadSpeed.Judge(100)],
        };
        OutcomeChannel mes = new(UploadChannelIds.Mes, UploadAttemptOutcome.Reject("MES 返回拒绝"));
        OutcomeChannel sendValue = new(UploadChannelIds.MesSendValue, UploadAttemptOutcome.Ok());
        ResultUploadDispatcher dispatcher = new([mes, sendValue], config);
        RightWiperResultCompletionService service = new(
            new OkPersistenceService(),
            config,
            sharedResources: null,
            new NullNotificationService(),
            new ResultUploadPayloadAssembler(),
            dispatcher,
            uploadPlanProvider: null,
            new RightWiperStatisticsService(config));
        List<string> progress = [];
        stationContext.ProgressReported += (_, e) => progress.Add(e.Message);

        PersistenceSaveResult saveResult = await service.SaveAndUploadAsync(stationContext, snapshot);

        Assert.True(saveResult.DatabaseSaved);
        Assert.Contains(
            string.Format(LanguageManager.Instance["RW_Log_MesUploadFailed"], "SN-MES", "MES 返回拒绝"),
            progress);
        Assert.Contains(
            string.Format(LanguageManager.Instance["RW_Log_MesSendValueOk"], "SN-MES"),
            progress);
    }

    public void Dispose()
    {
        if (Directory.Exists(_configDirectory))
        {
            Directory.Delete(_configDirectory, recursive: true);
        }
    }

    private sealed class RecordingChannel(string channelId) : IResultUploadChannel
    {
        public string ChannelId => channelId;
        public bool IsEnabled => true;
        public int UploadCount { get; private set; }

        public Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
        {
            UploadCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class OutcomeChannel(string channelId, UploadAttemptOutcome outcome) : IResultUploadChannelWithOutcome
    {
        public string ChannelId => channelId;
        public bool IsEnabled => true;

        public Task<UploadAttemptOutcome> TryUploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
            => Task.FromResult(outcome);

        public Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class OkPersistenceService : ITestResultPersistenceService
    {
        public Task<PersistenceSaveResult> SaveAsync(TestResultPersistenceContext context)
            => Task.FromResult(PersistenceSaveResult.Ok(context.SerialNumber));
    }

    private sealed class NullNotificationService : INotificationService
    {
        public void Info(string message) { }
        public void Success(string message) { }
        public void Warning(string message) { }
        public void Error(string message) { }
        public void WarningGlobal(string message) { }
        public void RaiseCard(string key, AppMessageLevel level, string title, string message, bool ack, bool sticky = false) { }
    }
}
