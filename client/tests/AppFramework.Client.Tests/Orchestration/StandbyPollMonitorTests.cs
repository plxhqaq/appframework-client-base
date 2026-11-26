using AppFramework.Orchestration.Stations;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// 待机轮询监控器 <see cref="StandbyPollMonitor"/> 的纯钳制逻辑护栏（G5-4 拆分自
/// <see cref="StationOrchestrator"/> 的 StartStandbyMonitor 周期解析，internal 经 InternalsVisibleTo 开放）。
///
/// 后台轮询循环依赖真实线程/PLC 运行时（硬件在环），不以假测试充数；此处仅钉住可脱机验证的
/// 「配置周期 → 安全区间 [20,5000] 钳制」这一 G5-6 决策，防止搬移后越界值不再被夹紧。
/// </summary>
public sealed class StandbyPollMonitorTests
{
    [Theory]
    [InlineData(100, 100)]     // 缺省值原样
    [InlineData(20, 20)]       // 恰为下界
    [InlineData(5000, 5000)]   // 恰为上界
    [InlineData(0, 20)]        // 下界以下（含 0/负）→ 夹紧到 20
    [InlineData(-500, 20)]
    [InlineData(1, 20)]
    [InlineData(99999, 5000)]  // 上界以上 → 夹紧到 5000
    [InlineData(5001, 5000)]
    public void ClampInterval_KeepsWithinSafeRange(int raw, int expected)
        => Assert.Equal(expected, StandbyPollMonitor.ClampInterval(raw));

    [Fact]
    public void ClampInterval_BoundsMatchConstants()
    {
        Assert.Equal(StandbyPollMonitor.MinMs, StandbyPollMonitor.ClampInterval(int.MinValue));
        Assert.Equal(StandbyPollMonitor.MaxMs, StandbyPollMonitor.ClampInterval(int.MaxValue));
    }
}
