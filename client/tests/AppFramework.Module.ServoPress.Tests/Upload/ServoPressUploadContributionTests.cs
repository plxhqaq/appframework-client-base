// ============================================================================
//  文件：ServoPressUploadContributionTests.cs
//  说明：上传编排断言（实施计划 §8.1「上传投影（5 字段透传）」）。
//        模块只声明「各通道发哪些项」；本测试锁定 5 通道视图口径与扩展字段
//        （unit / min / max / remark / elapsed_ms）不丢失——丢了就是上传报文
//        静默少字段，现场 MES/MQTT 侧无从判定。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module.ServoPress.Upload;
using AppFramework.Service.Upload;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary><see cref="ServoPressUploadContribution.BuildPlan"/> 的通道与字段口径断言。</summary>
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
            NodeId = "ServoPressStep1",
            SortNumber = 1,
            Value = value,
            Unit = "N",
            MinValue = minValue,
            MaxValue = maxValue,
            Remark = "预压",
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
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(
            Input(Item("预压_Pressure"), Item("预压_Displacement")))!;

        Assert.NotNull(plan);
        Assert.Equal(
            [UploadChannelIds.Mqtt, UploadChannelIds.Mes, UploadChannelIds.IoT, UploadChannelIds.DataSend, UploadChannelIds.MesSendValue],
            plan.Channels.Select(channel => channel.ChannelId).ToArray());
    }

    [Theory]
    [InlineData(UploadChannelIds.Mqtt)]
    [InlineData(UploadChannelIds.Mes)]
    [InlineData(UploadChannelIds.IoT)]
    [InlineData(UploadChannelIds.DataSend)]
    public void FullChannels_CarryEveryProducedItem(string channelId)
    {
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(
            Input(Item("预压_Pressure"), Item("预压_Displacement"), Item("保压_Pressure")))!;

        UploadChannelPlan channel = Channel(plan, channelId);

        Assert.NotNull(channel.Items);
        Assert.Equal(3, channel.Items!.Count);
        Assert.Null(channel.Header);          // 头部（OK/NG、工位等）由装配器算，模块不覆盖
        Assert.Null(channel.ExtraItems);
    }

    [Fact]
    public void MesSendValueChannel_DeclaresNoItems_OnlyHeader()
    {
        // 过站接口只需要头部 OK/NG：空集合 = 本通道不发项目（与「null = 全量」区分）
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(
            Input(Item("预压_Pressure")))!;

        UploadChannelPlan channel = Channel(plan, UploadChannelIds.MesSendValue);

        Assert.NotNull(channel.Items);
        Assert.Empty(channel.Items!);
    }

    [Fact]
    public void Projection_PassesThroughExtendedFields()
    {
        // 5 个扩展字段（unit/min/max/remark/elapsed_ms）是「对齐老程序报文」的全部抓手
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(
            Input(Item("预压_Pressure")))!;

        UploadItemProjection projection = Assert.Single(Channel(plan, UploadChannelIds.Mqtt).Items!);

        Assert.Equal("预压_Pressure", projection.ItemName);
        Assert.Equal(1500, projection.Value);
        Assert.Equal("N", projection.Unit);
        Assert.Equal(1000, projection.MinValue);
        Assert.Equal(2000, projection.MaxValue);
        Assert.Equal("预压", projection.Remark);
        Assert.Equal(1234.5, projection.ElapsedMs);
        Assert.True(projection.IsOk);
        Assert.True(projection.IsJudged);
    }

    [Fact]
    public void Projection_KeepsUnjudgedItemsWithNullThresholds()
    {
        // 未设判定阈值的步（老程序「不限」口径）仍要上传：值为记录值、阈值为 null，
        // 由各 Mapper 决定是否落字段（MES 只取参与判定的项）
        TestItemResult item = Item("保压_Pressure", isJudged: false, minValue: null, maxValue: null);

        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(Input(item))!;
        UploadItemProjection projection = Assert.Single(Channel(plan, UploadChannelIds.Mes).Items!);

        Assert.False(projection.IsJudged);
        Assert.Null(projection.MinValue);
        Assert.Null(projection.MaxValue);
        Assert.Equal("保压_Pressure", projection.ItemName);
    }

    [Fact]
    public void BuildPlan_ReturnsNull_WhenNoItemsProduced()
    {
        // 无产出项 = 不干预编排，交给装配器走全量（行为与模块未声明贡献一致）
        UploadPlan? plan = ServoPressUploadContribution.Instance.BuildPlan(Input());

        Assert.Null(plan);
    }

    [Fact]
    public void BuildPlan_PreservesItemOrder()
    {
        UploadPlan plan = ServoPressUploadContribution.Instance.BuildPlan(
            Input(Item("预压_Pressure"), Item("预压_Displacement"), Item("保压_Pressure"), Item("保压_Displacement")))!;

        Assert.Equal(
            ["预压_Pressure", "预压_Displacement", "保压_Pressure", "保压_Displacement"],
            Channel(plan, UploadChannelIds.Mqtt).Items!.Select(item => item.ItemName).ToArray());
    }

    [Fact]
    public void Instance_IsSingletonButConstructorIsPublicForDi()
    {
        // 描述符用 Instance、DI 以 Singleton 注册新实例：无状态，两者等价
        Assert.Same(ServoPressUploadContribution.Instance, ServoPressUploadContribution.Instance);

        UploadPlan a = ServoPressUploadContribution.Instance.BuildPlan(Input(Item("预压_Pressure")))!;
        UploadPlan b = new ServoPressUploadContribution().BuildPlan(Input(Item("预压_Pressure")))!;

        Assert.Equal(
            a.Channels.Select(channel => channel.ChannelId),
            b.Channels.Select(channel => channel.ChannelId));
    }
}
