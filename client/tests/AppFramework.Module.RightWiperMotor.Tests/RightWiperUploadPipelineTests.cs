using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.Upload;
using AppFramework.Service.Persistence;
using AppFramework.Service.Upload;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperUploadPipelineTests : IDisposable
{
    private readonly string _configDirectory = Path.Combine(Path.GetTempPath(), $"RightWiperUpload-{Guid.NewGuid():N}");

    [Fact]
    public void Assembler_CarriesExclusionsAndOmitsIncompleteItemsFromEveryChannel()
    {
        RightWiperTestSnapshot snapshot = RightWiperTestSnapshot.Empty(1, "工位1", "档案", DateTime.Now) with
        {
            SerialNumber = "SN-UPLOAD",
            RotationDirectionPassed = false,
        };
        GraphExecutionResult result = RightWiperResultProjection.ToExecutionResult(snapshot, new RightWiperProfileSection());
        TestResultPersistenceContext context = new() { ExecutionResult = result, SerialNumber = "SN-UPLOAD" };
        UploadPlan plan = RightWiperUploadContribution.Instance.BuildPlan(new(
            "RightWiperMotor", 1, "工位1", "SN-UPLOAD", "档案", DateTime.Now, result))!;

        TestResultUploadPayload payload = new ResultUploadPayloadAssembler().Assemble(context, plan)!;

        Assert.True(payload.IsChannelExcluded(UploadChannelIds.MesRelay));
        Assert.Equal(5, payload.ChannelViews!.Count);
        Assert.All(payload.ChannelViews.Values, view =>
        {
            UploadTestItem item = Assert.Single(view.Items);
            Assert.Equal(RightWiperResultProjection.RotationDirectionItemName, item.ItemName);
            Assert.Equal("false", item.StringValue);
            Assert.Null(item.Value);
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
}
