// ============================================================================
//  文件：LogBatchAggregatorTests.cs
//  说明：阶段 1（性能优化 A3）——守护 LogBatchAggregator 的攒窗语义：
//        urgent 判定、Drain 排空、Discard 丢弃，以及线程安全。
//        MainViewModel 用它 + DispatcherTimer 完成"Error 立即、其余 100ms 批"的分层刷新。
// ============================================================================

using AppFramework.Core.Share.Collections;

namespace AppFramework.Client.Tests.Core.Share;

public sealed class LogBatchAggregatorTests
{
    private static LogBatchAggregator<int> UnderUrgent(Func<int, bool> isUrgent) => new(isUrgent);

    [Fact]
    public void Enqueue_NonUrgent_ReturnsFalse_AndKeepsInQueue()
    {
        var agg = UnderUrgent(v => v >= 100);
        bool urgent = agg.Enqueue(1);

        Assert.False(urgent);
        Assert.Equal(1, agg.PendingCount);
    }

    [Fact]
    public void Enqueue_Urgent_ReturnsTrue_AndKeepsInQueue()
    {
        // urgent=true 只是给宿主的信号"该立刻 flush"，队列本身仍然收到条目
        var agg = UnderUrgent(v => v >= 100);
        bool urgent = agg.Enqueue(150);

        Assert.True(urgent);
        Assert.Equal(1, agg.PendingCount);
    }

    [Fact]
    public void Drain_ReturnsAllEnqueuedInOrder_AndEmptiesQueue()
    {
        var agg = UnderUrgent(_ => false);
        for (int i = 0; i < 5; i++) agg.Enqueue(i);

        List<int> batch = agg.Drain();

        Assert.Equal([0, 1, 2, 3, 4], batch);
        Assert.True(agg.IsEmpty);
        Assert.Equal(0, agg.PendingCount);
    }

    [Fact]
    public void Drain_OnEmptyQueue_ReturnsEmptyList()
    {
        var agg = UnderUrgent(_ => false);
        Assert.Empty(agg.Drain());
    }

    [Fact]
    public void Discard_ClearsQueue_WithoutReturningItems()
    {
        // MainViewModel 的"清空日志"按钮 → OnLogEntryCleared 会调 Discard，
        // 避免定时器晚一步把旧日志追回来。
        var agg = UnderUrgent(_ => false);
        agg.Enqueue(1);
        agg.Enqueue(2);
        agg.Enqueue(3);

        agg.Discard();

        Assert.True(agg.IsEmpty);
        Assert.Empty(agg.Drain());
    }

    [Fact]
    public async Task ConcurrentEnqueue_AllItemsSurviveUntilDrain()
    {
        // 线程安全：8 个生产者各塞 100 条，Drain 应拿到全部 800 条（顺序不保证，成员要保证）
        var agg = UnderUrgent(_ => false);
        var producers = new List<Task>();
        for (int p = 0; p < 8; p++)
        {
            int baseValue = p * 1000;
            producers.Add(Task.Run(() =>
            {
                for (int i = 0; i < 100; i++)
                {
                    agg.Enqueue(baseValue + i);
                }
            }));
        }

        await Task.WhenAll(producers);

        List<int> batch = agg.Drain();
        Assert.Equal(800, batch.Count);
        Assert.Equal(800, batch.Distinct().Count());
        for (int p = 0; p < 8; p++)
        {
            for (int i = 0; i < 100; i++)
            {
                Assert.Contains(p * 1000 + i, batch);
            }
        }
    }

    [Fact]
    public void NullIsUrgent_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new LogBatchAggregator<int>(null!));
    }
}
