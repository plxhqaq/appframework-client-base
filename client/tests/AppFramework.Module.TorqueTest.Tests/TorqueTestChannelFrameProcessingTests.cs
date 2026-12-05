using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.TorqueTest.Models;
using AppFramework.Module.TorqueTest.States;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.TorqueTest.Tests;

/// <summary>
/// 扭力测试帧数据处理 <see cref="TorqueTestContext.OnChannelFrame"/>（通道帧回调，纯内存确定性逻辑）
/// 与条码通配符规则 <see cref="ScanCodeValidationService.MatchesWildcardFilter"/> 的独立单元测试（执行计划 G6-5）。
///
/// 为什么值得测（编码规范「可测性优先本地确定性」/ K1）：
/// OnChannelFrame 是曲线数据的采集中枢——原点过滤、角度突变过滤、传感器超量程保护、
/// 扭矩上限提前回程、角度间隔分组取均值，全部在内存中按固定次序完成、不触碰 PLC，可确定性断言。
/// 其中「超量程保护」尤其关键（K1：C2A4 采集卡读失败也返回 0，靠量程/有效性判据兜住静默错误数据）；
/// 「分组取均值 + 突变过滤」的次序一旦漂移，曲线与判定会静默错位。这些正是旧程序 ProcessBatchData 的移植点。
/// MatchesWildcardFilter 是序列号校验的通配符分支（移植旧 NormalUtils.JudgeStringByFilter），与正则分支二选一。
///
/// 遵 R1：本文件只测 TorqueTest 自己的实现，不引用 VirtualPosition 的任何类型或用例。
/// 状态机「异步轮询转移」计时敏感、需真实线程机，不在此覆盖（见工程内说明），仅测其确定性子计算接缝。
/// </summary>
public sealed class TorqueTestChannelFrameProcessingTests
{
    /// <summary>
    /// 最小假 PLC：派生 <see cref="HardwareDeviceBase"/> 以获得硬件通用成员，仅补 IPlcClient 业务方法。
    /// OnChannelFrame 不使用 PLC，故读写方法一律抛 <see cref="NotImplementedException"/>（永不被调用）。
    /// </summary>
    private sealed class FakePlcClient : HardwareDeviceBase, IPlcClient
    {
        public FakePlcClient() : base("FakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc) { }

        public bool IsConnected => false;

        public Task<T> ReadAsync<T>(string address, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteAsync<T>(string address, T value, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task WriteBitAsync(string address, bool value, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StartJogAsync(string speedAddress, string directionAddress, float speed, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task StopJogAsync(string directionAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task ResetAlarmAsync(string alarmAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleAutoManualAsync(string autoSwitchAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<ushort> ToggleShieldingAsync(string shieldingAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task SetZeroPointAsync(string nowPositionAddress, string zeroPointSetAddress, CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        protected override void Dispose(bool disposing) { }
    }

    private static TorqueTestContext NewContext(
        double degInterval = 0,
        bool ignoreOrigin = false,
        bool ignoreMutation = false,
        double mutationInterval = 0,
        TorqueTestProfileSection? runSettings = null)
    {
        // 采集参数由模块档案段承载，构造段承接同样语义（无段时取档案段默认档）
        TorqueTestProfileSection run = runSettings ?? new TorqueTestProfileSection();
        run.DegInterval = degInterval;
        run.IsIgnoreOrigin = ignoreOrigin;
        run.IsIgnoreMutationAngle = ignoreMutation;
        run.AngleMutationInterval = mutationInterval;

        var profile = new TestProfile
        {
            ModuleSection = run,
        };

        return new TorqueTestContext(1, "ST1", "P1", new FakePlcClient())
        {
            Profile = profile,
        };
    }

    /// <summary>构造一帧：Samples 每个元素为 [X 主轴, Y 力值]。</summary>
    private static ChannelFrame Frame(params double[][] samples)
        => new("FakePlc", ["ChX", "ChY"], samples);

    [Fact]
    public void NoGrouping_KeepsEachPointInOrder()
    {
        // DegInterval=0 → 不分组，逐点保留，去程快照与输入顺序一致
        TorqueTestContext ctx = NewContext(degInterval: 0);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([0.2, 10], [0.7, 20]));

        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Equal([0.2, 0.7], xs);
        Assert.Equal([10, 20], ys);
    }

    [Fact]
    public void AngleGrouping_AveragesYPerGroupAndFlushesOnGroupChange()
    {
        // DegInterval=1 → Round(x/1)*1 归组：0.2/0.4→0 组（均值 15）；1.3→1 组触发前组提交，StopCollection 提交末组
        TorqueTestContext ctx = NewContext(degInterval: 1.0);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([0.2, 10], [0.4, 20], [1.3, 30]));
        ctx.StopCollection();

        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Equal([0.0, 1.0], xs);
        Assert.Equal([15, 30], ys);
    }

    [Fact]
    public void IgnoreOrigin_SkipsZeroZeroSample()
    {
        // 忽略原点开启时 (X=0 且 Y=0) 被丢弃；(0, 非0) 因不满足“双零”仍保留
        TorqueTestContext ctx = NewContext(degInterval: 0, ignoreOrigin: true);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([0, 0], [0, 1]));

        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Single(xs);
        Assert.Equal([0.0], xs);
        Assert.Equal([1.0], ys);
    }

    [Fact]
    public void IgnoreMutation_DropsSampleExceedingAngleInterval_AndKeepsSubsequentInTolerance()
    {
        // 突变阈值 1.0：x 0→5 跨度 5>1 被丢弃（仅推进 _lastX），随后 5.5 相对 5 跨度 0.5≤1 保留
        TorqueTestContext ctx = NewContext(degInterval: 0, ignoreMutation: true, mutationInterval: 1.0);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([0, 1], [5, 2], [5.5, 3]));

        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Equal([0.0, 5.5], xs);
        Assert.Equal([1, 3], ys);
    }

    [Fact]
    public void OverRange_SetsEmergencyRequestedAndSkipsSample()
    {
        // |Y| 达量程 → 置急停请求且该点不入曲线（K1 数据有效性兜底）
        TorqueTestContext ctx = NewContext(degInterval: 0);
        ctx.SensorTorqueRange = 100;
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([10, 150]));

        Assert.True(ctx.EmergencyRequested);
        (double[] xs, _) = ctx.GetGoSnapshot();
        Assert.Empty(xs);
    }

    [Fact]
    public void UnderRange_DoesNotTriggerEmergency()
    {
        TorqueTestContext ctx = NewContext(degInterval: 0);
        ctx.SensorTorqueRange = 100;
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([10, 50]));

        Assert.False(ctx.EmergencyRequested);
        (double[] xs, _) = ctx.GetGoSnapshot();
        Assert.Single(xs);
    }

    [Fact]
    public void TorqueAtThreshold_SetsEarlyReturnRequested()
    {
        // 提前回程阈值 = TorqueLimitHigh × TorqueLimitPercentHigh = 90；Y=95 越阈 → 置提前回程请求（样本仍入曲线）
        var run = new TorqueTestProfileSection { TorqueChecked = true, TorqueLimitHigh = 100, TorqueLimitPercentHigh = 0.9 };
        TorqueTestContext ctx = NewContext(degInterval: 0, runSettings: run);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([10, 95]));

        Assert.True(ctx.EarlyReturnRequested);
        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Equal([10], xs);
        Assert.Equal([95], ys);
    }

    [Fact]
    public void TorqueBelowThreshold_DoesNotRequestEarlyReturn()
    {
        var run = new TorqueTestProfileSection { TorqueChecked = true, TorqueLimitHigh = 100, TorqueLimitPercentHigh = 0.9 };
        TorqueTestContext ctx = NewContext(degInterval: 0, runSettings: run);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([10, 50]));

        Assert.False(ctx.EarlyReturnRequested);
    }

    [Fact]
    public void Monitoring_EnqueuesZeroCheckSampleWithoutEnteringCurve()
    {
        // 仅监视（未开收集）：样本入清零监视队列，不进曲线缓冲
        TorqueTestContext ctx = NewContext(degInterval: 0);
        ctx.StartZeroCheckMonitoring();

        ctx.OnChannelFrame(Frame([3, 4]));

        Assert.True(ctx.TryDequeueZeroCheckSample(out double x, out double y));
        Assert.Equal(3, x);
        Assert.Equal(4, y);
        (double[] xs, _) = ctx.GetGoSnapshot();
        Assert.Empty(xs);
    }

    [Theory]
    [InlineData("ABC", "ABC", true)]      // 逐字相等
    [InlineData("A*C", "ABC", true)]      // * 匹配单字符
    [InlineData("A*C", "AXC", true)]      // * 匹配任意字符
    [InlineData("A*C", "ABD", false)]     // 末位不匹配
    [InlineData("AB", "ABC", false)]      // 长度不等 → 失败（等长匹配语义）
    [InlineData("ABC", "AB", false)]      // 长度不等 → 失败
    [InlineData("", "whatever", true)]    // 空规则 → 放行
    public void MatchesWildcardFilter_ReturnsExpected(string pattern, string input, bool expected)
    {
        Assert.Equal(expected, ScanCodeValidationService.MatchesWildcardFilter(input, pattern));
    }

    [Fact]
    public void MatchesWildcardFilter_NullInput_WithNonEmptyPattern_Fails()
    {
        // 非空规则下 input 为 null → 长度校验前判负（防御分支）
        Assert.False(ScanCodeValidationService.MatchesWildcardFilter(null!, "A*C"));
    }
}
