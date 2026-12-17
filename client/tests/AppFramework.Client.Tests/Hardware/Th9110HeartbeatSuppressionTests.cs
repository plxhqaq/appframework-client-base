// ============================================================================
//  文件：Th9110HeartbeatSuppressionTests.cs
//  说明：TH9110 测试期间心跳挂起的回归护栏（配对修复 G4-TH9110 心跳缺陷）。
//        现场事实：仪表在测试流程中只自动返回结果帧，不响应 *IDN? 等查询
//        指令 → 心跳探测必超时，统一心跳服务累计连续失败后 DisconnectAsync
//        关串口，把进行中的 2-3 分钟测试当场 abort；探测还会占用传输层
//        单查询等待槽，有把自动返回结果帧误吞成探测响应的风险。
//        现状：所有仪表统一关闭主动心跳（ProbeMode=None），任何探测都不下发
//        指令且恒判存活；离线由指令无返回内容或手动重连驱动。SuppressHeartbeat
//        保留作协调器兼容租约，释放后也不恢复探测 I/O。
// ============================================================================

using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH9110;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// <see cref="IInstrumentHeartbeatControl.SuppressHeartbeat"/> 与
/// <see cref="Abstractions.IHardwareDevice.ProbeAliveAsync"/> 的无心跳语义断言。
/// </summary>
public sealed class Th9110HeartbeatSuppressionTests
{
    private static Th9110Device CreateDevice() =>
        new("TH9110-test", new Th9110ConnectionOptions { Mode = Th9110TransportMode.Com, PortName = "COM999" });

    [Fact]
    public async Task SuppressedProbe_IsAlive_NotJudgedDead()
    {
        // 缺陷复现主案：挂起期间探测必须判活（修复前：仪表忙不响应/未连接均判死 → 心跳服务关链路 abort 测试）
        using Th9110Device device = CreateDevice();
        IDisposable lease = device.SuppressHeartbeat();

        Assert.True(await device.ProbeAliveAsync());
    }

    [Fact]
    public async Task ReleasedProbe_ResumesNormalJudgement()
    {
        using Th9110Device device = CreateDevice();
        IDisposable lease = device.SuppressHeartbeat();
        lease.Dispose();

        // 心跳已全局禁用：释放租约后未连接设备也不再判死/发探测指令
        Assert.Equal(HeartbeatProbeMode.None, device.ProbeMode);
        Assert.True(await device.ProbeAliveAsync());
    }

    [Fact]
    public async Task NestedSuppression_StaysAliveUntilLastLeaseReleased()
    {
        using Th9110Device device = CreateDevice();
        IDisposable outer = device.SuppressHeartbeat();
        IDisposable inner = device.SuppressHeartbeat();
        outer.Dispose();

        Assert.True(await device.ProbeAliveAsync()); // 外层解除，内层仍持有 → 仍挂起
        inner.Dispose();

        Assert.True(await device.ProbeAliveAsync()); // 心跳禁用后解除租约仍恒判存活
    }

    [Fact]
    public async Task DoubleDispose_IsIdempotent_NextSuppressionStillWorks()
    {
        using Th9110Device device = CreateDevice();
        IDisposable lease = device.SuppressHeartbeat();
        lease.Dispose();
        lease.Dispose(); // 同一租约重复释放必须作废（缺陷：计数被减成负数，下次挂起直接失效）

        IDisposable second = device.SuppressHeartbeat();
        Assert.True(await device.ProbeAliveAsync());
        second.Dispose();
    }
}
