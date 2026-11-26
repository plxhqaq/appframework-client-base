// ============================================================================
//  文件：TorqueUploadContributionTests.cs
//  说明：需求2 / D5：扭力模块上传编排口径的护栏。
//    ① MES 只发参与判定的项；② IoT 全量；③ 数采只发 Go/Back/Total 关键项；
//    ④ MQTT 全量 + TestType=TorqueTest 常量项；
//    ⑤ 输出节点改名导致关键项匹配落空 → 数采退化为全量（不会一项都不发）；
//    ⑥ 无产出项 → 返回 null（全量回退）。
//  纯内存断言（不建采集/PLC 连接）。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module.TorqueTest.Upload;
using AppFramework.Service.Upload;

namespace AppFramework.Module.TorqueTest.Tests.Upload;

/// <summary><see cref="TorqueUploadContribution"/> 的按通道编排口径。</summary>
public sealed class TorqueUploadContributionTests
{
    private static readonly TorqueUploadContribution Contribution = TorqueUploadContribution.Instance;

    [Fact]
    public void BuildPlan_MesCarriesOnlyJudgedItems()
    {
        UploadPlan plan = Build(("Go", true), ("Back", true), ("Total", true), ("过程值", false));

        Assert.Equal(
            new[] { "Go", "Back", "Total" },
            Channel(plan, UploadChannelIds.Mes).Items!.Select(i => i.ItemName));
    }

    [Fact]
    public void BuildPlan_IotCarriesAllItems()
    {
        UploadPlan plan = Build(("Go", true), ("Back", true), ("Total", true), ("过程值", false));

        Assert.Equal(4, Channel(plan, UploadChannelIds.IoT).Items!.Count);
    }

    [Fact]
    public void BuildPlan_DataSendCarriesOnlyKeyItems()
    {
        UploadPlan plan = Build(("Go", true), ("Back", true), ("Total", true), ("过程值", false));

        Assert.Equal(
            new[] { "Go", "Back", "Total" },
            Channel(plan, UploadChannelIds.DataSend).Items!.Select(i => i.ItemName));
    }

    [Fact]
    public void BuildPlan_DataSendFallsBackToAll_WhenKeyNamesDoNotMatch()
    {
        // 用户改了输出节点名 → 关键项名匹配落空 → 退化为全量，避免「一项都不发」
        UploadPlan plan = Build(("TorqueGo", true), ("TorqueBack", false));

        Assert.Equal(
            new[] { "TorqueGo", "TorqueBack" },
            Channel(plan, UploadChannelIds.DataSend).Items!.Select(i => i.ItemName));
    }

    [Fact]
    public void BuildPlan_MqttCarriesAllItemsPlusTestTypeConstant()
    {
        UploadPlan plan = Build(("Go", true), ("Back", true));

        UploadChannelPlan mqtt = Channel(plan, UploadChannelIds.Mqtt);

        Assert.Equal(2, mqtt.Items!.Count);
        UploadItemProjection testType = Assert.Single(mqtt.ExtraItems!);
        Assert.Equal(TorqueUploadContribution.TestTypeItemName, testType.ItemName);
        Assert.Equal(TorqueTestContext.ModuleIdValue, testType.StringValue);
    }

    [Fact]
    public void BuildPlan_NoItems_ReturnsNull()
    {
        Assert.Null(Contribution.BuildPlan(Input(Result())));
    }

    // ===== 辅助 =====

    private static UploadPlan Build(params (string Name, bool Judged)[] items)
    {
        UploadPlan? plan = Contribution.BuildPlan(Input(Result(items)));
        Assert.NotNull(plan);
        return plan;
    }

    private static UploadChannelPlan Channel(UploadPlan plan, string channelId) =>
        Assert.Single(plan.Channels, c => string.Equals(c.ChannelId, channelId, StringComparison.OrdinalIgnoreCase));

    private static GraphExecutionResult Result(params (string Name, bool Judged)[] items)
    {
        List<TestItemResult> results = [];
        int sortNumber = 1;
        foreach ((string name, bool judged) in items)
        {
            results.Add(new TestItemResult
            {
                ItemName = name,
                SortNumber = sortNumber++,
                Value = sortNumber,
                IsJudged = judged,
                IsOk = true,
                IsSuccess = true,
            });
        }

        return new GraphExecutionResult { ItemResults = results, IsEmptyCurve = false, OverallOk = true };
    }

    private static UploadPlanInput Input(GraphExecutionResult result) => new(
        TorqueTestContext.ModuleIdValue, 1, "工位1", "SN1", "A1", DateTime.Now, result);
}
