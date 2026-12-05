using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Module.VirtualPosition.States;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.VirtualPosition.Tests;

/// <summary>
/// 虚位测试帧数据处理 <see cref="VirtualPositionContext.OnChannelFrame"/>（通道帧回调，纯内存确定性逻辑）
/// 与条码通配符规则 <see cref="ScanCodeValidationService.MatchesWildcardFilter"/> 的独立单元测试（执行计划 G6-5）。
///
/// 与 TorqueTest 的对应实现虽结构近似，但依 R1「模块逻辑完全隔离」本工程各自独立成文：
/// 自带假 PLC、自带断言、不引用 TorqueTest 工程的任何类型或用例。此处锁定的是虚位模块自己的数据采集中枢——
/// 原点/突变过滤、传感器超量程保护（K1：读失败返 0 需有效性判据兜底）、力值上限提前回程、角度间隔分组取均值，
/// 全在内存按固定次序完成、不触碰 PLC，可确定性断言；异步轮询的状态转移计时敏感，不在此覆盖。
/// </summary>
public sealed class VirtualPositionChannelFrameProcessingTests
{
    /// <summary>最小假 PLC：派生 <see cref="HardwareDeviceBase"/> 只补 IPlcClient 业务方法；OnChannelFrame 不用 PLC，方法一律抛异常占位。</summary>
    private sealed class FakePlcClient : HardwareDeviceBase, IPlcClient
    {
        public FakePlcClient() : base("VpFakePlc", "TestPlc", "TestPlc", HardwareCategory.Plc) { }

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

    private static VirtualPositionContext NewContext(
        double degInterval = 0,
        bool ignoreOrigin = false,
        bool ignoreMutation = false,
        double mutationInterval = 0,
        VirtualPositionProfileSection? runSettings = null)
    {
        // 采集参数由模块档案段承载，构造段承接同样语义（无段时取档案段默认档）
        VirtualPositionProfileSection run = runSettings ?? new VirtualPositionProfileSection();
        run.DegInterval = degInterval;
        run.IsIgnoreOrigin = ignoreOrigin;
        run.IsIgnoreMutationAngle = ignoreMutation;
        run.AngleMutationInterval = mutationInterval;

        var profile = new TestProfile
        {
            ModuleSection = run,
        };

        return new VirtualPositionContext(2, "VP2", "PV2", new FakePlcClient())
        {
            Profile = profile,
        };
    }

    private static ChannelFrame Frame(params double[][] samples)
        => new("VpFakePlc", ["ChX", "ChY"], samples);

    [Fact]
    public void NoGrouping_KeepsEachPointInOrder()
    {
        VirtualPositionContext ctx = NewContext(degInterval: 0);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([1.5, 8], [2.5, 16]));

        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Equal([1.5, 2.5], xs);
        Assert.Equal([8, 16], ys);
    }

    [Fact]
    public void AngleGrouping_AveragesYPerGroupAndFlushesOnGroupChange()
    {
        // DegInterval=1 → 2.2/2.4 归到 2 组（均值 25），3.6 归到 4 组触发前组提交，StopCollection 提交末组
        VirtualPositionContext ctx = NewContext(degInterval: 1.0);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([2.2, 20], [2.4, 30], [3.6, 40]));
        ctx.StopCollection();

        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Equal([2.0, 4.0], xs);
        Assert.Equal([25, 40], ys);
    }

    [Fact]
    public void Go2Phase_RoutesToGo2BufferAndLeavesGoBackEmpty()
    {
        // 虚位第三段：StartGo2Collection 后投递的帧应落入 Go2 缓冲，不污染 Go/Back
        VirtualPositionContext ctx = NewContext(degInterval: 0);
        ctx.StartGo2Collection();

        ctx.OnChannelFrame(Frame([3.5, 10], [4.5, 20]));

        (double[] go2Xs, double[] go2Ys) = ctx.GetGo2Snapshot();
        Assert.Equal([3.5, 4.5], go2Xs);
        Assert.Equal([10, 20], go2Ys);
        (double[] goXs, _) = ctx.GetGoSnapshot();
        Assert.Empty(goXs);
        (double[] backXs, _) = ctx.GetBackSnapshot();
        Assert.Empty(backXs);
    }

    [Fact]
    public void Go2Phase_AngleGroupingAveragesYPerGroup()
    {
        // 二次去程同样适用角度间隔分组：2.2/2.4 归 2 组（均值 25），3.6 归 4 组，StopCollection 提交末组
        VirtualPositionContext ctx = NewContext(degInterval: 1.0);
        ctx.StartGo2Collection();

        ctx.OnChannelFrame(Frame([2.2, 20], [2.4, 30], [3.6, 40]));
        ctx.StopCollection();

        (double[] xs, double[] ys) = ctx.GetGo2Snapshot();
        Assert.Equal([2.0, 4.0], xs);
        Assert.Equal([25, 40], ys);
    }

    [Fact]
    public void IgnoreOrigin_SkipsZeroZeroSample()
    {
        VirtualPositionContext ctx = NewContext(degInterval: 0, ignoreOrigin: true);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([0, 0], [0, 2]));

        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Single(xs);
        Assert.Equal([0.0], xs);
        Assert.Equal([2.0], ys);
    }

    [Fact]
    public void IgnoreMutation_DropsSampleExceedingAngleInterval()
    {
        // 阈值 1.0：0→6 跨度 6>1 丢弃（仅推进 _lastX），随后 6.8 相对 6 跨度 0.8≤1 保留
        VirtualPositionContext ctx = NewContext(degInterval: 0, ignoreMutation: true, mutationInterval: 1.0);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([0, 1], [6, 2], [6.8, 3]));

        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Equal([0.0, 6.8], xs);
        Assert.Equal([1, 3], ys);
    }

    [Fact]
    public void OverRange_SetsEmergencyRequestedAndSkipsSample()
    {
        VirtualPositionContext ctx = NewContext(degInterval: 0);
        ctx.SensorTorqueRange = 200;
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([12, 260]));

        Assert.True(ctx.EmergencyRequested);
        (double[] xs, _) = ctx.GetGoSnapshot();
        Assert.Empty(xs);
    }

    [Fact]
    public void UnderRange_DoesNotTriggerEmergency()
    {
        VirtualPositionContext ctx = NewContext(degInterval: 0);
        ctx.SensorTorqueRange = 200;
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([12, 60]));

        Assert.False(ctx.EmergencyRequested);
        (double[] xs, _) = ctx.GetGoSnapshot();
        Assert.Single(xs);
    }

    [Fact]
    public void TorqueAtThreshold_SetsEarlyReturnRequested()
    {
        // 阈值 = 80 × 0.9 = 72；Y=75 越阈 → 置提前回程请求（样本仍入曲线）
        var run = new VirtualPositionProfileSection { TorqueChecked = true, TorqueLimitHigh = 80, TorqueLimitPercentHigh = 0.9 };
        VirtualPositionContext ctx = NewContext(degInterval: 0, runSettings: run);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([12, 75]));

        Assert.True(ctx.EarlyReturnRequested);
        (double[] xs, double[] ys) = ctx.GetGoSnapshot();
        Assert.Equal([12], xs);
        Assert.Equal([75], ys);
    }

    [Fact]
    public void TorqueBelowThreshold_DoesNotRequestEarlyReturn()
    {
        var run = new VirtualPositionProfileSection { TorqueChecked = true, TorqueLimitHigh = 80, TorqueLimitPercentHigh = 0.9 };
        VirtualPositionContext ctx = NewContext(degInterval: 0, runSettings: run);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([12, 40]));

        Assert.False(ctx.EarlyReturnRequested);
    }

    [Fact]
    public void BackPhase_BelowReturnLowThreshold_SetsReturnLowTorqueRequested()
    {
        // 回程低限阈值 = -5 × 0.8 = -4；Y=-10 越阈 → 置回程低限请求（样本仍入回程曲线）
        var run = new VirtualPositionProfileSection
        {
            TorqueChecked = true,
            TorqueLimitLow = -5,
            TorqueLimitPercentLow = 0.8,
        };
        VirtualPositionContext ctx = NewContext(degInterval: 0, runSettings: run);
        ctx.StartBackCollection();

        ctx.OnChannelFrame(Frame([12, -10]));

        Assert.True(ctx.ReturnLowTorqueRequested);
        (double[] _, double[] ys) = ctx.GetBackSnapshot();
        Assert.Equal([-10], ys);
    }

    [Fact]
    public void BackPhase_AboveReturnLowThreshold_DoesNotRequest()
    {
        var run = new VirtualPositionProfileSection
        {
            TorqueChecked = true,
            TorqueLimitLow = -5,
            TorqueLimitPercentLow = 0.8,
        };
        VirtualPositionContext ctx = NewContext(degInterval: 0, runSettings: run);
        ctx.StartBackCollection();

        ctx.OnChannelFrame(Frame([12, -2]));

        Assert.False(ctx.ReturnLowTorqueRequested);
    }

    [Fact]
    public void GoPhase_AtReturnLowValue_DoesNotSetReturnLowTorqueRequested()
    {
        // 去程只认上限、回程才认下限：同一负值在 Go 相不得置回程低限请求（防两相标志串用）
        var run = new VirtualPositionProfileSection
        {
            TorqueChecked = true,
            TorqueLimitLow = -5,
            TorqueLimitPercentLow = 0.8,
            TorqueLimitHigh = 80,
            TorqueLimitPercentHigh = 0.9,
        };
        VirtualPositionContext ctx = NewContext(degInterval: 0, runSettings: run);
        ctx.StartGoCollection();

        ctx.OnChannelFrame(Frame([12, -10]));

        Assert.False(ctx.ReturnLowTorqueRequested);
        Assert.False(ctx.EarlyReturnRequested);
    }

    [Fact]
    public void Monitoring_EnqueuesZeroCheckSampleWithoutEnteringCurve()
    {
        VirtualPositionContext ctx = NewContext(degInterval: 0);
        ctx.StartZeroCheckMonitoring();

        ctx.OnChannelFrame(Frame([5, 6]));

        Assert.True(ctx.TryDequeueZeroCheckSample(out double x, out double y));
        Assert.Equal(5, x);
        Assert.Equal(6, y);
        (double[] xs, _) = ctx.GetGoSnapshot();
        Assert.Empty(xs);
    }

    [Theory]
    [InlineData("XYZ", "XYZ", true)]      // 逐字相等
    [InlineData("X*Z", "XYZ", true)]      // * 匹配单字符
    [InlineData("X*Z", "XQZ", true)]      // * 匹配任意字符
    [InlineData("X*Z", "XYW", false)]     // 末位不匹配
    [InlineData("XY", "XYZ", false)]      // 长度不等 → 失败（等长匹配语义）
    [InlineData("", "anycity", true)]     // 空规则 → 放行
    public void MatchesWildcardFilter_ReturnsExpected(string pattern, string input, bool expected)
    {
        Assert.Equal(expected, ScanCodeValidationService.MatchesWildcardFilter(input, pattern));
    }

    [Fact]
    public void MatchesWildcardFilter_NullInput_WithNonEmptyPattern_Fails()
    {
        Assert.False(ScanCodeValidationService.MatchesWildcardFilter(null!, "X*Z"));
    }
}
