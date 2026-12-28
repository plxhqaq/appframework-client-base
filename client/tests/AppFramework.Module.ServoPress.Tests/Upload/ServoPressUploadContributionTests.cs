// ============================================================================
//  文件：ServoPressUploadContributionTests.cs
//  说明：上传编排断言（5 通道口径 + 压机 NG 全项 FAIL 投影 + 扩展字段透传）。
// ============================================================================

using System.Text;
using System.Text.Json;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.ServoPress;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;
using AppFramework.Module.ServoPress.Upload;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Upload;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressUploadContributionTests
{
    private static TestItemResult Item(
        string name,
        double? value = 1500,
        bool isOk = true,
        bool isJudged = true,
        double? minValue = 1000,
        double? maxValue = 2000) => new()
        {
            ItemName = name,
            NodeId = "out_max_pressure",
            SortNumber = 1,
            Value = value,
            Unit = "N",
            MinValue = minValue,
            MaxValue = maxValue,
            Remark = "最大压力",
            ElapsedMs = 1234.5,
            IsOk = isOk,
            IsJudged = isJudged,
            IsSuccess = true,
            ShouldPersist = true,
        };

    private static UploadPlanInput Input(params TestItemResult[] items) => new(
        "ServoPress",
        1,
        "工位1",
        "SN0001",
        "压机档案",
        new DateTime(2025, 9, 1, 8, 0, 0),
        new GraphExecutionResult
        {
            ItemResults = [.. items],
            IsEmptyCurve = false,
            OverallOk = items.All(item => item.IsOk),
        });

    private static UploadChannelPlan Channel(UploadPlan plan, string channelId) =>
        plan.Channels.Single(channel => channel.ChannelId == channelId);

    [Fact]
    public void BuildPlan_DeclaresAllFiveChannels()
    {
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(Input(Item("最大压力")))!;
        Assert.NotNull(plan);
        Assert.Equal(
            [UploadChannelIds.Mqtt, UploadChannelIds.Mes, UploadChannelIds.IoT, UploadChannelIds.DataSend, UploadChannelIds.MesSendValue],
            plan.Channels.Select(channel => channel.ChannelId).ToArray());
    }

    [Theory]
    [InlineData(UploadChannelIds.Mqtt)]
    [InlineData(UploadChannelIds.IoT)]
    [InlineData(UploadChannelIds.DataSend)]
    public void FullChannels_CarryEveryProducedItem(string channelId)
    {
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(
            Input(Item("最大压力"), Item("最后压力", 1400)))!;
        UploadChannelPlan channel = Channel(plan, channelId);
        Assert.Equal(2, channel.Items!.Count);
        Assert.Null(channel.Header);
    }

    [Fact]
    public void MesChannel_PromotesUnjudgedItemsToJudgedForUpload()
    {
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(
            Input(Item("最大压力", isJudged: true), Item("未设范围项", isJudged: false)))!;
        List<UploadItemProjection> mes = [.. Channel(plan, UploadChannelIds.Mes).Items!];
        Assert.Equal(2, mes.Count);
        Assert.All(mes, i => Assert.True(i.IsJudged));
        Assert.All(mes, i => Assert.True(i.IsOk));
    }

    [Fact]
    public void MesSendValueChannel_OnlyHeader()
    {
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(Input(Item("最大压力")))!;
        Assert.Empty(Channel(plan, UploadChannelIds.MesSendValue).Items!);
    }

    [Fact]
    public void Projection_PassesThroughExtendedFields()
    {
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(Input(Item("最大压力")))!;
        UploadItemProjection p = Assert.Single(Channel(plan, UploadChannelIds.Mqtt).Items!);
        Assert.Equal("最大压力", p.ItemName);
        Assert.Equal(1500, p.Value);
        Assert.Equal("N", p.Unit);
        Assert.Equal(1000, p.MinValue);
        Assert.Equal(2000, p.MaxValue);
        Assert.Equal("最大压力", p.Remark);
        Assert.Equal(1234.5, p.ElapsedMs);
        Assert.True(p.IsOk);
        Assert.True(p.IsJudged);
    }

    [Fact]
    public void PressNg_ProjectsAllItemsAsFailedAndIncludesPressResultItem()
    {
        TestItemResult press = new()
        {
            ItemName = "压机判定",
            NodeId = "press_result",
            Value = null,
            StringValue = "NG：压机NG代码 40：本步序压力过高",
            IsJudged = true,
            IsOk = false,
            IsSuccess = true,
            SortNumber = 0,
            ShouldPersist = true
        };
        TestItemResult dataItem = Item("最大压力", isJudged: false);
        UploadPlanInput input = new(
            "ServoPress", 1, "工位1", "SN0001", "档案", DateTime.Now,
            new GraphExecutionResult { ItemResults = [press, dataItem], OverallOk = false });

        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(input)!;
        List<UploadItemProjection> mqtt = [.. Channel(plan, UploadChannelIds.Mqtt).Items!];
        Assert.Equal(2, mqtt.Count);
        Assert.All(mqtt, i => Assert.False(i.IsOk));
        Assert.All(mqtt, i => Assert.True(i.IsJudged));
        Assert.Contains(mqtt, i => i.ItemName == "压机判定" && i.StringValue!.Contains("40"));

        List<UploadItemProjection> mes = [.. Channel(plan, UploadChannelIds.Mes).Items!];
        Assert.Equal(2, mes.Count);
        Assert.Contains(mes, i => i.ItemName == "压机判定" && !i.IsOk);
    }

    [Fact]
    public void BuildPlan_ReturnsNull_WhenNoItemsProduced()
    {
        Assert.Null(ServoPressUploadContribution.Instance.BuildPlan(Input()));
    }

    [Fact]
    public void PersistenceExtraFiles_WritesRunDataJsonAndStepCsv()
    {
        ServoPressStationSection station = ServoPressStationSection.CreateDefault();
        station.PressureUnitMode = ServoPressureUnitMode.Newton;
        ServoPressProfileSection profile = new()
        {
            Steps =
            [
                new ServoPressStep
                {
                    StepSortNumber = 1,
                    StepName = "压装",
                    StepInstructioMode = 2,
                    StepTriggerConditions = 1,
                    StepPressureMin = 1000,
                    StepPressureMax = 2000
                }
            ]
        };
        ServoPressSnapshot snapshot = new()
        {
            State = 20,
            CurrentStep = 1,
            MaxPressureKg = 1500,
            EndPressureKg = 1450,
            MaxPositionMm = 12.5,
            EndPositionMm = 12.0,
            StepEndPositionMm = 12.0,
            StepEndPressureKg = 1450,
            StepMaxPressureKg = 1500,
            StepPeakTorquePercent = 18,
            ResultBlockFresh = true,
            SampledAt = DateTime.Now,
            SampledAtLocal = DateTimeOffset.Now
        };
        ServoPressEvaluation evaluation = new(
            new GraphExecutionResult { OverallOk = true }, ServoPressPressResult.Ok, 0, "", true, "software", 1500, 1450, true, 18, 3200);
        string json = ServoPressRunMetadata.BuildJson(
            profile, station, snapshot, evaluation, [], "SN001", "档案A", DateTime.Now.AddSeconds(-3), DateTime.Now, 100);
        using (JsonDocument doc = JsonDocument.Parse(json))
        {
            Assert.Equal("SN001", doc.RootElement.GetProperty("serialNumber").GetString());
            Assert.Equal("N", doc.RootElement.GetProperty("unit").GetProperty("display").GetString());
            Assert.Equal(1500, doc.RootElement.GetProperty("press").GetProperty("maxPressureKg").GetDouble());
            Assert.Equal(1, doc.RootElement.GetProperty("steps").GetArrayLength());
        }

        PersistencePayload payload = new();
        payload.Entries.Add(new PersistenceEntry
        {
            SourceName = ServoPressRunMetadata.EntryName,
            Kind = DataKind.String,
            StringValue = json
        });
        string csv = ServoPressRunMetadata.BuildStepsCsvFromMetadata(json, "N")!;
        Assert.Contains("步序,名称", csv);
        Assert.Contains("压装", csv);
        Assert.Contains("12", csv);

        // 通过模块持久化贡献生成额外文件
        AppFramework.Module.ServoPress.Upload.ServoPressPersistenceContribution contribution =
            AppFramework.Module.ServoPress.Upload.ServoPressPersistenceContribution.Instance;
        Assert.Contains(AppFramework.Data.Processing.Models.PersistenceContentKind.All, contribution.DeclaredContentKinds);
        var ctx = new AppFramework.Module.ModuleFileContentContext(
            "档案A", "SN001", "1", evaluation.ExecutionResult, payload, null, null,
            new Dictionary<string, CurveData>());
        IReadOnlyList<AppFramework.Module.FileContentItem> files = contribution.FileContentProviders.Single().GenerateContent(ctx);
        Assert.Contains(files, f => f.RelativePath == "运行数据.json");
        Assert.Contains(files, f => f.RelativePath == "压装步序.csv");
        Assert.Contains("SN001", Encoding.UTF8.GetString(files.Single(f => f.RelativePath == "运行数据.json").Content));
    }
}
