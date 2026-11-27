// ============================================================================
//  文件：UploadPlanProjectionTests.cs
//  说明：需求2（模块自定义上传编排）的投影护栏。
//
//  锁六件事（全部为纯内存、无网络/无 UI）：
//    ① plan = null → 载荷与改造前完全一致（全量 + 无视图表）；
//    ② 通道 Items 指定 → 只含指定项，其它通道仍全量（ForChannel 未命中回退自身）；
//    ③ 空 Items 集合 = 本通道不发项目（与 null 的「全量」语义区分）；
//    ④ Header 覆盖只改指定字段，未指定字段保留装配器原值；
//    ⑤ ExtraItems 追加在筛选结果之后（常量/派生项）；
//    ⑥ 未知通道忽略且不影响已知通道；视图自身不再持有视图（防递归）。
// ============================================================================

using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence;
using AppFramework.Service.Upload;

namespace AppFramework.Client.Tests.Upload;

/// <summary>载荷装配器的按通道投影行为（需求2 / D3）。</summary>
public sealed class UploadPlanProjectionTests
{
    private readonly ResultUploadPayloadAssembler _assembler = new();

    [Fact]
    public void Assemble_WithoutPlan_KeepsLegacyFullPayload()
    {
        TestResultUploadPayload payload = Assemble(plan: null);

        Assert.Null(payload.ChannelViews);
        Assert.Equal(3, payload.Items.Count);
        // 无编排时 ForChannel 原样返回自身（调度器改造前行为）
        Assert.Same(payload, payload.ForChannel(UploadChannelIds.Mes));
    }

    [Fact]
    public void Assemble_ChannelItems_AreFilteredPerChannel()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan(UploadChannelIds.Mes, [Projection("Item1")]),
        ]);

        TestResultUploadPayload payload = Assemble(plan);

        // 主载荷仍是全量（历史/其它消费者不受影响）
        Assert.Equal(3, payload.Items.Count);
        // 指定通道只含指定项
        Assert.Equal(new[] { "Item1" }, payload.ForChannel(UploadChannelIds.Mes).Items.Select(i => i.ItemName));
        // 未编排的通道回退全量
        Assert.Equal(3, payload.ForChannel(UploadChannelIds.IoT).Items.Count);
    }

    [Fact]
    public void Assemble_EmptyChannelItems_MeansSendNoItems()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan(UploadChannelIds.DataSend, []),
        ]);

        TestResultUploadPayload payload = Assemble(plan);

        Assert.Empty(payload.ForChannel(UploadChannelIds.DataSend).Items);
    }

    [Fact]
    public void Assemble_HeaderOverride_AppliesOnlySpecifiedFields()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan(
                UploadChannelIds.Mes,
                Items: null,
                Header: new UploadHeaderProjection { OverallOk = false, OverallLevel = "NG" }),
        ]);

        TestResultUploadPayload view = Assemble(plan).ForChannel(UploadChannelIds.Mes);

        Assert.False(view.OverallOk);
        Assert.Equal("NG", view.OverallLevel);
        // 未覆盖字段保留装配器原值
        Assert.Equal("SN001", view.SerialNumber);
        Assert.Equal("1#工位", view.StationNumber);
        Assert.Equal("工位1", view.StationName);
        Assert.Equal("A1", view.ArchiveName);
        Assert.Equal("op", view.Operator);
        // Header 为 null 的通道不受影响
        Assert.True(Assemble(plan).ForChannel(UploadChannelIds.IoT).OverallOk);
    }

    [Fact]
    public void Assemble_ExtraItems_AreAppendedAfterSelectedItems()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan(
                UploadChannelIds.Mqtt,
                Items: [Projection("Item1")],
                ExtraItems:
                [
                    new UploadItemProjection("TestType", null, "TorqueTest", IsOk: true, IsJudged: false, Level: null),
                ]),
        ]);

        TestResultUploadPayload view = Assemble(plan).ForChannel(UploadChannelIds.Mqtt);

        Assert.Equal(new[] { "Item1", "TestType" }, view.Items.Select(i => i.ItemName));
        Assert.Equal("TorqueTest", view.Items[^1].StringValue);
    }

    [Fact]
    public void Assemble_UnknownChannel_IsIgnored_WithoutAffectingKnownChannels()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan("NotAChannel", []),
            new UploadChannelPlan(UploadChannelIds.Mes, [Projection("Item1")]),
        ]);

        TestResultUploadPayload payload = Assemble(plan);

        Assert.Equal(new[] { "Item1" }, payload.ForChannel(UploadChannelIds.Mes).Items.Select(i => i.ItemName));
        // 未知通道不产生视图
        Assert.False(payload.ChannelViews!.ContainsKey("NotAChannel"));
    }

    [Fact]
    public void Assemble_OnlyUnknownChannels_KeepsFullPayload()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan("NotAChannel", []),
        ]);

        TestResultUploadPayload payload = Assemble(plan);

        Assert.Null(payload.ChannelViews);
        Assert.Equal(3, payload.Items.Count);
    }

    [Fact]
    public void Assemble_ChannelViews_DoNotNest()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan(UploadChannelIds.Mes, [Projection("Item1")]),
        ]);

        TestResultUploadPayload payload = Assemble(plan);

        Assert.NotNull(payload.ChannelViews);
        foreach (TestResultUploadPayload view in payload.ChannelViews!.Values)
        {
            // 视图再持有视图表会让 ForChannel 递归到同一张表
            Assert.Null(view.ChannelViews);
        }
    }

    [Fact]
    public void Assemble_MesRelayOnlyPolicy_PropagatesToPayloadAndChannelView()
    {
        UploadPlan plan = new(
            [new UploadChannelPlan(UploadChannelIds.MesRelay, null)],
            [UploadChannelIds.MesRelay]);

        TestResultUploadPayload payload = Assemble(plan);

        Assert.True(payload.IsChannelAllowed(UploadChannelIds.MesRelay));
        Assert.False(payload.IsChannelAllowed(UploadChannelIds.Mes));
        Assert.False(payload.IsChannelAllowed(UploadChannelIds.IoT));
        Assert.True(payload.ForChannel(UploadChannelIds.MesRelay).IsChannelAllowed(UploadChannelIds.MesRelay));
    }

    [Fact]
    public async Task Dispatch_MesRelayOnlyPolicy_SkipsAllOtherEnabledChannels()
    {
        string directory = Path.Combine(Path.GetTempPath(), "upload-policy-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using ConfigManager config = new(new ConfigOptions { BaseDirectory = directory, EnableFileWatcher = false });
        config.Set(new SoftwareSettings { EnableResultUpload = true });
        RecordingChannel mes = new(UploadChannelIds.Mes);
        RecordingChannel iot = new(UploadChannelIds.IoT);
        RecordingChannel relay = new(UploadChannelIds.MesRelay);
        ResultUploadDispatcher dispatcher = new([mes, iot, relay], config);
        TestResultUploadPayload payload = Assemble(new(
            [new UploadChannelPlan(UploadChannelIds.MesRelay, null)],
            [UploadChannelIds.MesRelay]));
        try
        {
            await dispatcher.DispatchAsync(payload);

            Assert.Empty(mes.Payloads);
            Assert.Empty(iot.Payloads);
            Assert.Single(relay.Payloads);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task Dispatch_EmptyAllowedChannels_SendsNothing()
    {
        string directory = Path.Combine(Path.GetTempPath(), "upload-policy-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        using ConfigManager config = new(new ConfigOptions { BaseDirectory = directory, EnableFileWatcher = false });
        config.Set(new SoftwareSettings { EnableResultUpload = true });
        RecordingChannel relay = new(UploadChannelIds.MesRelay);
        ResultUploadDispatcher dispatcher = new([relay], config);
        TestResultUploadPayload payload = Assemble(new([], []));
        try
        {
            await dispatcher.DispatchAsync(payload);

            Assert.Empty(relay.Payloads);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ForChannel_IsCaseInsensitive()
    {
        UploadPlan plan = new(
        [
            new UploadChannelPlan("mes", [Projection("Item1")]),
        ]);

        TestResultUploadPayload payload = Assemble(plan);

        Assert.Equal(new[] { "Item1" }, payload.ForChannel(UploadChannelIds.Mes).Items.Select(i => i.ItemName));
    }

    // ===== 辅助 =====

    private TestResultUploadPayload Assemble(UploadPlan? plan)
    {
        TestResultUploadPayload? payload = _assembler.Assemble(Context(), plan);
        Assert.NotNull(payload);
        return payload;
    }

    private sealed class RecordingChannel(string channelId) : IResultUploadChannel
    {
        public string ChannelId { get; } = channelId;
        public bool IsEnabled => true;
        public List<TestResultUploadPayload> Payloads { get; } = [];
        public Task UploadAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
        {
            Payloads.Add(payload);
            return Task.CompletedTask;
        }
    }

    private static UploadItemProjection Projection(string itemName) =>
        new(itemName, Value: 1.5, StringValue: null, IsOk: true, IsJudged: true, Level: null);

    /// <summary>三个判定项的最小持久化上下文（装配器只读 ExecutionResult 与头部字段）。</summary>
    private static TestResultPersistenceContext Context()
    {
        List<TestItemResult> items = [];
        for (int i = 1; i <= 3; i++)
        {
            items.Add(new TestItemResult
            {
                ItemName = $"Item{i}",
                SortNumber = i,
                Value = i,
                IsOk = true,
                IsJudged = true,
                IsSuccess = true,
            });
        }

        return new TestResultPersistenceContext
        {
            StationNumber = 1,
            StationName = "工位1",
            SerialNumber = "SN001",
            ArchiveName = "A1",
            StartedAt = DateTime.Now.AddSeconds(-3),
            FinishedAt = DateTime.Now,
            ModuleId = "TestModule",
            OperatorName = "op",
            ExecutionResult = new GraphExecutionResult
            {
                ItemResults = items,
                IsEmptyCurve = false,
                OverallOk = true,
            },
        };
    }
}
