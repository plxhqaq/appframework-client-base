using System.Collections.Concurrent;
using System.Diagnostics;
using AppFramework.Hardware.DataAcquisition.EventBus;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Client.Tests.EventBus;

/// <summary>
/// F7 数据事件总线（<see cref="DataEventBus{T}"/>）的纯行为测试：无需硬件、UI 或数据库。
/// 作为客户端测试工程（G1-1）的首个用例，直接守护阶段 F 刚落地的扇出改造。
/// </summary>
public sealed class DataEventBusTests
{
    private static DataCollectorRecord<int> Make(int value) => new()
    {
        Source = "test",
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        Data = value,
    };

    /// <summary>轮询等待条件成立；超时则返回，交由后续断言失败（避免 Thread.Sleep 死等）。</summary>
    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs)
            {
                return;
            }

            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task FanOut_DeliversEveryRecord_ToEachIndependentSubscriber()
    {
        using var bus = new DataEventBus<int>();
        var subA = new ConcurrentQueue<int>();
        var subB = new ConcurrentQueue<int>();

        using IDisposable tokenA = bus.Subscribe(r => subA.Enqueue(r.Data));
        using IDisposable tokenB = bus.Subscribe(r => subB.Enqueue(r.Data));

        const int total = 5;
        for (int i = 0; i < total; i++)
        {
            await bus.PublishAsync(Make(i));
        }

        await WaitUntilAsync(() => subA.Count == total && subB.Count == total);

        Assert.Equal(total, subA.Count);
        Assert.Equal(total, subB.Count);
        Assert.Equal([0, 1, 2, 3, 4], subA.OrderBy(x => x));
        Assert.Equal([0, 1, 2, 3, 4], subB.OrderBy(x => x));
    }

    [Fact]
    public async Task DropWrite_WhenSubscriberStalls_DropsOverflowAndCounts()
    {
        using var bus = new DataEventBus<int>();

        // 消费者被 gate 永久阻塞：第一条进入处理、队列(cap=1)容纳第二条，其后到达的记录应被 DropWrite 丢弃并计数。
        using var gate = new ManualResetEventSlim(false);
        using IDisposable token = bus.Subscribe(
            (_, _) =>
            {
                gate.Wait();
                return Task.CompletedTask;
            },
            BusDropPolicy.DropWrite,
            capacity: 1);

        const int total = 20;
        for (int i = 0; i < total; i++)
        {
            await bus.PublishAsync(Make(i));
        }

        await WaitUntilAsync(() => bus.GetMetrics().Subscribers.Single().DroppedCount > 0);

        SubscriberMetrics only = bus.GetMetrics().Subscribers.Single();
        Assert.Equal(BusDropPolicy.DropWrite, only.Policy);
        Assert.Equal(1, only.Capacity);
        Assert.True(only.DroppedCount > 0, $"期望丢弃计数 > 0，实际 {only.DroppedCount}");

        // 释放消费者，确保 Dispose 前消费任务不悬挂。
        gate.Set();
    }

    [Fact]
    public async Task GetMetrics_ReflectsPublishedCount_AndActiveSubscribers()
    {
        using var bus = new DataEventBus<int>();
        int processed = 0;
        using IDisposable token = bus.Subscribe(_ => Interlocked.Increment(ref processed));

        const int total = 3;
        for (int i = 0; i < total; i++)
        {
            await bus.PublishAsync(Make(i));
        }

        await WaitUntilAsync(() => Volatile.Read(ref processed) == total);

        DataEventBusMetrics metrics = bus.GetMetrics();
        Assert.Equal("Int32", metrics.DataType);
        Assert.Equal(total, metrics.PublishedCount);
        Assert.Equal(1, metrics.ActiveSubscribers);
        Assert.Equal(total, metrics.Subscribers.Single().ProcessedCount);
    }
}
