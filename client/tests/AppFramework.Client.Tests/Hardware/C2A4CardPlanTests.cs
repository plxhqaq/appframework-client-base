using AppFramework.Hardware.DataAcquisition.C2A4.Manager;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// C2A4 多卡总线编址计划 <see cref="C2A4CardPlan"/>（纯函数，不触碰原生 P/Invoke）。
///
/// 守护历史故障：多张 C2A4 卡在设置页里「从站号」都停在默认值 1 时，协调器曾按重复值去重只启动
/// 首张卡的定时器，而每个采集器仍用配置值 1 读取——结果所有卡都显示 1 号卡数据、其余卡 FIFO 无人消费。
/// 编址计划把配置值降级为「排序提示」，实际从站号统一分配为 1..N：正常配置行为不变，
/// 重复/缺口按（配置从站号，列表下标）重排后连续编号，各卡拿到互不相同的从站。
/// </summary>
public sealed class C2A4CardPlanTests
{
    private static C2A4CardConfig Card(string name, int configuredSlaveId, string port = "NIC")
        => new(name, configuredSlaveId, port, 1000);

    [Fact]
    public void Assign_SequentialConfig_KeepsConfiguredNumbers()
    {
        IReadOnlyList<C2A4CardSlot> slots = C2A4CardPlan.Assign(
        [
            Card("Card1", 1),
            Card("Card2", 2),
            Card("Card3", 3),
        ]);

        Assert.Equal(["Card1", "Card2", "Card3"], slots.Select(s => s.Name));
        Assert.Equal([1, 2, 3], slots.Select(s => s.SlaveNo));
        Assert.False(C2A4CardPlan.NeedsNormalization(slots));
    }

    [Fact]
    public void Assign_AllDefaultOne_AssignsDistinctNumbersByListOrder()
    {
        // 历史故障形态：新增的多张 C2A4 卡从站号全是默认值 1
        IReadOnlyList<C2A4CardSlot> slots = C2A4CardPlan.Assign(
        [
            Card("Card1", 1),
            Card("Card2", 1),
            Card("Card3", 1),
        ]);

        Assert.Equal(["Card1", "Card2", "Card3"], slots.Select(s => s.Name));
        Assert.Equal([1, 2, 3], slots.Select(s => s.SlaveNo));
        Assert.Equal(3, slots.Select(s => s.SlaveNo).Distinct().Count());
        Assert.True(C2A4CardPlan.NeedsNormalization(slots));
    }

    [Fact]
    public void Assign_OutOfOrderConfig_SortsByConfiguredThenListIndex()
    {
        IReadOnlyList<C2A4CardSlot> slots = C2A4CardPlan.Assign(
        [
            Card("Card3", 3),
            Card("Card1", 1),
            Card("Card2", 2),
        ]);

        // 顺序 = 网卡拼接顺序 = 定时器启动顺序；实际号连续分配
        Assert.Equal(["Card1", "Card2", "Card3"], slots.Select(s => s.Name));
        Assert.Equal([1, 2, 3], slots.Select(s => s.SlaveNo));
        Assert.False(C2A4CardPlan.NeedsNormalization(slots));
    }

    [Fact]
    public void Assign_GappedConfig_NormalizesToContiguous()
    {
        IReadOnlyList<C2A4CardSlot> slots = C2A4CardPlan.Assign(
        [
            Card("Card1", 1),
            Card("Card3", 3),
        ]);

        Assert.Equal([1, 2], slots.Select(s => s.SlaveNo));
        Assert.Equal([1, 3], slots.Select(s => s.ConfiguredSlaveId));
        Assert.True(C2A4CardPlan.NeedsNormalization(slots));
    }

    [Fact]
    public void Assign_DuplicateAndGapMixed_AvoidsCollision()
    {
        IReadOnlyList<C2A4CardSlot> slots = C2A4CardPlan.Assign(
        [
            Card("A", 2),
            Card("B", 1),
            Card("C", 2),
        ]);

        // 配置 1 排最前，两个配置 2 按列表下标先后
        Assert.Equal(["B", "A", "C"], slots.Select(s => s.Name));
        Assert.Equal([1, 2, 3], slots.Select(s => s.SlaveNo));
        Assert.True(C2A4CardPlan.NeedsNormalization(slots));
    }

    [Fact]
    public void Assign_CarriesPortAndSampleRate()
    {
        IReadOnlyList<C2A4CardSlot> slots = C2A4CardPlan.Assign(
        [
            new C2A4CardConfig("A", 1, "NIC-A", 2000),
            new C2A4CardConfig("B", 2, "NIC-B", 500),
        ]);

        Assert.Equal("NIC-A", slots[0].NetworkPorts);
        Assert.Equal(2000, slots[0].SampleRateHz);
        Assert.Equal("NIC-B", slots[1].NetworkPorts);
        Assert.Equal(500, slots[1].SampleRateHz);
    }

    [Fact]
    public void Assign_Empty_ReturnsEmpty()
    {
        IReadOnlyList<C2A4CardSlot> slots = C2A4CardPlan.Assign([]);

        Assert.Empty(slots);
        Assert.False(C2A4CardPlan.NeedsNormalization(slots));
    }

    [Fact]
    public void Assign_Null_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => C2A4CardPlan.Assign(null!));
    }
}
