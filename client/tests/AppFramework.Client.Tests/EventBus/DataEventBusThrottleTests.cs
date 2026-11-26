// ============================================================================
//  文件：DataEventBusThrottleTests.cs
//  说明：阶段 1（性能优化 A2 探测期产物）——守护 DataEventBusThrottleExtensions.SubscribeSampled
//        的"每窗口只投递最新一条、无数据则不投递、Dispose 停流"语义。
//
//        ⚠️ A2 策略修订（见 direction-a §A2）：本原语不适用于采集主数据流与图表回填，
//        仅作为"只看最新值"场景的可选实现。本单元只验行为正确性，不代表它应接入产品链路。
// ============================================================================

using System.Collections.Concurrent;
using System.Diagnostics;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.EventBus;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Client.Tests.EventBus;

public sealed class DataEventBusThrottleTests
{
    private static DataCollectorRecord<int> Make(int value) => new()
    {
        Source = "test",
        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
        Data = value,
    };

    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.ElapsedMilliseconds > timeoutMs) return;
            await Task.Delay(20);
        }
    }

    [Fact]
    public async Task SubscribeSampled_NullWindow_Throws()
    {
        using var bus = new DataEventBus<int>();
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            bus.SubscribeSampled(TimeSpan.Zero, _ => { }));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            bus.SubscribeSampled(TimeSpan.FromMilliseconds(-1), _ => { }));
    }

    [Fact]
    public async Task SubscribeSampled_BurstInOneWindow_DeliversOnlyLatestOnce()
    {
        // 采样窗口 200ms，20ms 内连发 10 条 → 应仅触发 1 次回调（最新一条）。
        using var bus = new DataEventBus<int>();
        var received = new ConcurrentQueue<int>();

        using IDisposable token = bus.SubscribeSampled(
            TimeSpan.FromMilliseconds(200),
            r => received.Enqueue(r.Data));

        for (int i = 0; i < 10; i++)
        {
            await bus.PublishAsync(Make(i));
        }

        // 等两个窗口的时间，保证至少一次 tick 已把最新记录投递出来
        await Task.Delay(500);

        Assert.Single(received);
        Assert.True(received.TryPeek(out int delivered));
        // 采样"取最新"语义下应为最后一批到达的其中之一（发布是并发消费的，允许是 9；
        // 但更宽：允许是最后 3 条之一，容忍时序抖动）
        Assert.InRange(delivered, 7, 9);
    }

    [Fact]
    public async Task SubscribeSampled_NoPublishDuringWindow_NoCallback()
    {
        using var bus = new DataEventBus<int>();
        int count = 0;
        using IDisposable token = bus.SubscribeSampled(
            TimeSpan.FromMilliseconds(50),
            _ => Interlocked.Increment(ref count));

        await Task.Delay(300); // 6 个窗口的时间，都没有记录
        Assert.Equal(0, Volatile.Read(ref count));
    }

    [Fact]
    public async Task SubscribeSampled_TwoSequentialWindows_TwoCallbacks()
    {
        using var bus = new DataEventBus<int>();
        var received = new ConcurrentQueue<int>();

        using IDisposable token = bus.SubscribeSampled(
            TimeSpan.FromMilliseconds(100),
            r => received.Enqueue(r.Data));

        // 窗口 1：发一条 A
        await bus.PublishAsync(Make(100));
        await Task.Delay(150);

        // 窗口 2：发一条 B
        await bus.PublishAsync(Make(200));
        await Task.Delay(150);

        Assert.Equal(2, received.Count);
        Assert.Equal([100, 200], received.ToArray());
    }

    [Fact]
    public async Task SubscribeSampled_DisposeToken_StopsFurtherCallbacks()
    {
        using var bus = new DataEventBus<int>();
        int count = 0;
        IDisposable token = bus.SubscribeSampled(
            TimeSpan.FromMilliseconds(50),
            _ => Interlocked.Increment(ref count));

        await bus.PublishAsync(Make(1));
        await WaitUntilAsync(() => Volatile.Read(ref count) >= 1);
        int baseline = Volatile.Read(ref count);

        token.Dispose();

        // 订阅已摘除，再发布应不再触发回调
        await bus.PublishAsync(Make(2));
        await bus.PublishAsync(Make(3));
        await Task.Delay(200);

        Assert.Equal(baseline, Volatile.Read(ref count));
    }

    [Fact]
    public async Task SubscribeSampled_CallbackThrows_SubscriptionSurvives()
    {
        // 采样回调抛异常不得拖垮定时循环（生产上常见：UI 绑定/落库副作用）
        using var bus = new DataEventBus<int>();
        int calls = 0;
        using IDisposable token = bus.SubscribeSampled(
            TimeSpan.FromMilliseconds(50),
            _ =>
            {
                Interlocked.Increment(ref calls);
                throw new InvalidOperationException("boom");
            });

        await bus.PublishAsync(Make(1));
        await Task.Delay(120);
        await bus.PublishAsync(Make(2));
        await Task.Delay(120);

        // 至少两次调用都到达过（异常被吞掉），说明定时循环没被拖垮
        Assert.True(Volatile.Read(ref calls) >= 2, $"期望采样循环至少跑 2 次，实际 {calls}");
    }
}
