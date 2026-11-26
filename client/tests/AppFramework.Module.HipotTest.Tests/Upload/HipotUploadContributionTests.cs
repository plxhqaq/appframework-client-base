// ============================================================================
//  文件：HipotUploadContributionTests.cs
//  说明：需求2 / D5：绝缘耐压模块上传编排口径的护栏。
//    ① MES 只发参与判定的项；② IoT 全量；③ 数采只发直流耐压/绝缘电阻两个关键步骤；
//    ④ MQTT 全量 + TestType=HipotTest 常量项；⑤ 无产出项时不干预（返回 null = 全量回退）。
//  纯内存断言（不建仪表连接、不写库）。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module.HipotTest.Upload;
using AppFramework.Service.Upload;

namespace AppFramework.Module.HipotTest.Tests.Upload;

/// <summary><see cref="HipotUploadContribution"/> 的按通道编排口径。</summary>
public sealed class HipotUploadContributionTests
{
    private static readonly HipotUploadContribution Contribution = HipotUploadContribution.Instance;

    [Fact]
    public void BuildPlan_MesCarriesOnlyJudgedItems()
    {
        UploadPlan plan = Build(
            (HipotTestResultComposer.DcItemName, true),
            (HipotTestResultComposer.IrItemName, true),
            ("过程值", false));

        UploadChannelPlan mes = Channel(plan, UploadChannelIds.Mes);

        Assert.Equal(
            new[] { HipotTestResultComposer.DcItemName, HipotTestResultComposer.IrItemName },
            mes.Items!.Select(i => i.ItemName));
    }

    [Fact]
    public void BuildPlan_IotCarriesAllItems()
    {
        UploadPlan plan = Build(
            (HipotTestResultComposer.DcItemName, true),
            (HipotTestResultComposer.IrItemName, true),
            ("过程值", false));

        Assert.Equal(3, Channel(plan, UploadChannelIds.IoT).Items!.Count);
    }

    [Fact]
    public void BuildPlan_DataSendCarriesOnlyKeySteps()
    {
        UploadPlan plan = Build(
            (HipotTestResultComposer.DcItemName, true),
            (HipotTestResultComposer.IrItemName, true),
            ("附加判定项", true));

        Assert.Equal(
            new[] { HipotTestResultComposer.DcItemName, HipotTestResultComposer.IrItemName },
            Channel(plan, UploadChannelIds.DataSend).Items!.Select(i => i.ItemName));
    }

    [Fact]
    public void BuildPlan_MqttCarriesAllItemsPlusTestTypeConstant()
    {
        UploadPlan plan = Build(
            (HipotTestResultComposer.DcItemName, true),
            (HipotTestResultComposer.IrItemName, true));

        UploadChannelPlan mqtt = Channel(plan, UploadChannelIds.Mqtt);

        // Items 保留全量产出项，TestType 常量项单独放 ExtraItems（装配时追加）
        Assert.Equal(2, mqtt.Items!.Count);
        UploadItemProjection testType = Assert.Single(mqtt.ExtraItems!);
        Assert.Equal(HipotUploadContribution.TestTypeItemName, testType.ItemName);
        Assert.Equal(HipotTestContext.ModuleIdValue, testType.StringValue);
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
        HipotTestContext.ModuleIdValue, 1, "工位1", "SN1", "A1", DateTime.Now, result);
}
