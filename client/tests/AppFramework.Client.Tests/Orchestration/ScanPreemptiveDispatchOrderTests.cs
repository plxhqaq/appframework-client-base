// ============================================================================
//  文件：ScanPreemptiveDispatchOrderTests.cs
//  说明：抢占式扫码「按进入等待扫码态的时间顺序派码（FIFO）」的核心排序纯函数护栏
//        （ScanManager.OrderByAwaitingEntry）。这是用户新增逻辑的可测接缝：
//        同一扫码枪已有工位进入序列号校验时，条码投给「最早进入等待态」的工位。
//        排序本身是脱离硬件/线程的纯函数（给定条目 + 进入时刻 → 有序清单），
//        属本地确定性单测（G1-7）。Orchestration 工程已对 AppFramework.Client.Tests
//        开 InternalsVisibleTo（沿用 HasStationModuleChanged 内部接缝先例）。
// ============================================================================

using AppFramework.Orchestration.Stations;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// <see cref="ScanManager"/> 抢占派码 FIFO 排序（<c>OrderByAwaitingEntry</c>）的行为断言。
/// </summary>
public sealed class ScanPreemptiveDispatchOrderTests
{
    private static readonly DateTime Base = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Empty_ReturnsEmpty()
    {
        List<string> result = ScanManager.OrderByAwaitingEntry(Array.Empty<string>(), _ => (DateTime?)null);
        Assert.Empty(result);
    }

    [Fact]
    public void SingleItem_ReturnsItself()
    {
        List<string> result = ScanManager.OrderByAwaitingEntry(new[] { "A" }, _ => Base);
        Assert.Equal(["A"], result);
    }

    [Fact]
    public void MultipleItems_SortedByEntryTimeAscending()
    {
        var times = new Dictionary<string, DateTime>
        {
            ["C"] = Base.AddSeconds(10),
            ["A"] = Base.AddSeconds(1),
            ["B"] = Base.AddSeconds(5),
        };
        IReadOnlyList<string> items = ["C", "A", "B"];

        List<string> result = ScanManager.OrderByAwaitingEntry(
            items, s => times.TryGetValue(s, out DateTime t) ? t : (DateTime?)null);

        // 最早进入的 A 排最前（应最先拿到条码）
        Assert.Equal(["A", "B", "C"], result);
    }

    [Fact]
    public void MissingTimestamp_SortedLast_PreservingOriginalRelativeOrder()
    {
        var times = new Dictionary<string, DateTime> { ["X"] = Base.AddSeconds(1) };
        IReadOnlyList<string> items = ["M1", "X", "M2"];

        List<string> result = ScanManager.OrderByAwaitingEntry(
            items, s => times.TryGetValue(s, out DateTime t) ? t : (DateTime?)null);

        // 有时刻的 X 在前；无时刻的 M1/M2 按原序排在后（进入事件未被捕获时不误判为最早）
        Assert.Equal(["X", "M1", "M2"], result);
    }

    [Fact]
    public void EqualTimestamps_AreStableByOriginalOrder()
    {
        var times = new Dictionary<string, DateTime> { ["A"] = Base, ["B"] = Base, ["C"] = Base };
        IReadOnlyList<string> items = ["C", "B", "A"];

        List<string> result = ScanManager.OrderByAwaitingEntry(items, s => times[s]);

        // 同刻按原候选顺序稳定保序，避免非确定抖动
        Assert.Equal(["C", "B", "A"], result);
    }
}
