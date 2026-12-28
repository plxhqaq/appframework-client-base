// ============================================================================
//  文件：ServoPressSignalDebouncerTests.cs
//  说明：通讯交互信号防抖（默认 100ms）断言：离散信号需稳定满防抖时间才切换，
//        瞬态抖动被丢弃，模拟量实时透传；软件触发默认输入防抖同样为 100ms。
// ============================================================================

using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressSignalDebouncerTests
{
    private static ServoPressSnapshot Snap(int state, int ngCode = 0, double pressure = 0) => new()
    {
        EnableState = 1,
        State = state,
        CurrentStep = 1,
        NgCode = ngCode,
        PressureKg = pressure,
        OutputFunctionStateBits = state == 30 ? 1 << 3 : 1 << 2,
        SampledAt = DateTime.Now,
        SampledAtLocal = DateTimeOffset.Now
    };

    [Fact]
    public void Debouncer_FirstSnapshotAccepted_AndStableTransitionAcceptedAfter100ms()
    {
        ServoPressSignalDebouncer debouncer = new();
        DateTimeOffset t0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ServoPressSnapshot standby = Snap((int)ServoDriverState.StandbyAuto, pressure: 10);
        ServoPressSnapshot running = Snap((int)ServoDriverState.ApproachingTheTargetPosition, pressure: 100);

        Assert.Equal(standby.State, debouncer.Apply(standby, 100, t0).State);

        // 状态刚变化：仍保留旧离散值，模拟量立即透传
        ServoPressSnapshot filtered = debouncer.Apply(running, 100, t0.AddMilliseconds(20));
        Assert.Equal(standby.State, filtered.State);
        Assert.False(filtered.IsBusy); // 保留旧输出位
        Assert.Equal(100, filtered.PressureKg);

        // 未满 100ms 仍不切换
        filtered = debouncer.Apply(running, 100, t0.AddMilliseconds(119));
        Assert.Equal(standby.State, filtered.State);

        // 满 100ms 后采信新状态
        filtered = debouncer.Apply(running, 100, t0.AddMilliseconds(120));
        Assert.Equal(running.State, filtered.State);
        Assert.True(filtered.IsOkSignal);
    }

    [Fact]
    public void Debouncer_TransientNoiseLessThan100msIsDiscarded()
    {
        ServoPressSignalDebouncer debouncer = new();
        DateTimeOffset t0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        ServoPressSnapshot normal = Snap((int)ServoDriverState.ApproachingTheTargetPosition);
        ServoPressSnapshot ngSpike = Snap((int)ServoDriverState.ProductNg, ngCode: 40);
        ServoPressSnapshot normalLater = Snap((int)ServoDriverState.ApproachingTheTargetPosition, pressure: 200);

        debouncer.Apply(normal, 100, t0);
        // NG 抖动只持续 50ms，随后恢复正常 → 不应被采信
        Assert.Equal(normal.State, debouncer.Apply(ngSpike, 100, t0.AddMilliseconds(20)).State);
        Assert.Equal(normal.State, debouncer.Apply(ngSpike, 100, t0.AddMilliseconds(70)).State);
        ServoPressSnapshot back = debouncer.Apply(normalLater, 100, t0.AddMilliseconds(90));
        Assert.Equal(normal.State, back.State);
        Assert.Equal(0, back.NgCode);
        Assert.Equal(200, back.PressureKg);
        Assert.False(debouncer.HasPending);

        // 真正持续 NG 超过 100ms 才采信
        debouncer.Apply(ngSpike, 100, t0.AddMilliseconds(100));
        ServoPressSnapshot stableNg = debouncer.Apply(ngSpike, 100, t0.AddMilliseconds(200));
        Assert.Equal(ngSpike.State, stableNg.State);
        Assert.Equal(40, stableNg.NgCode);
    }

    [Fact]
    public void Debouncer_ZeroMsBypassesFilter_AndResetAcceptsNextSnapshotImmediately()
    {
        ServoPressSignalDebouncer debouncer = new();
        DateTimeOffset t0 = DateTimeOffset.Now;
        debouncer.Apply(Snap(1), 0, t0);
        ServoPressSnapshot direct = debouncer.Apply(Snap(30, 40), 0, t0);
        Assert.Equal(30, direct.State);

        debouncer.Reset();
        Assert.False(debouncer.HasPending);
        ServoPressSnapshot afterReset = debouncer.Apply(Snap(2), 100, t0);
        Assert.Equal(2, afterReset.State);
    }

    [Fact]
    public void SoftwareTrigger_DefaultDebounceIs100ms()
    {
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        Assert.Equal(100, section.TriggerDebounceMs);
        Assert.Equal(100, section.SignalDebounceMs);
        Assert.Equal(100, new ServoPressSampler().SignalDebounceMs);
    }
}
