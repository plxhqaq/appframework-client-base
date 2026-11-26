// ============================================================================
//  文件：Th9110HeartbeatSuppressionTests.cs
//  说明：TH9110 测试期间心跳挂起的回归护栏（配对修复 G4-TH9110 心跳缺陷）。
//        现场事实：仪表在测试流程中只自动返回结果帧，不响应 *IDN? 等查询
//        指令 → 心跳探测必超时，统一心跳服务累计连续失败后 DisconnectAsync
//        关串口，把进行中的 2-3 分钟测试当场 abort；探测还会占用传输层
//        单查询等待槽，有把自动返回结果帧误吞成探测响应的风险。
//        契约：挂起句柄持有期间探测视为存活且不下发任何指令；全部释放后
//        恢复常规判活（未连接判死，交回心跳服务重连闭环）。
// ============================================================================

using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH9110;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// <see cref="IInstrumentHeartbeatControl.SuppressHeartbeat"/> 与
/// <see cref="Abstractions.IHardwareDevice.ProbeAliveAsync"/> 的挂起语义断言
/// （纯逻辑，不建物理连接：未连接设备的常规判死路径即足以观测 gate 行为）。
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

        // 释放后恢复常规判活：未连接设备判死（交回心跳/重连服务闭环）
        Assert.False(await device.ProbeAliveAsync());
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

        Assert.False(await device.ProbeAliveAsync()); // 全部解除后恢复常规判定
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
