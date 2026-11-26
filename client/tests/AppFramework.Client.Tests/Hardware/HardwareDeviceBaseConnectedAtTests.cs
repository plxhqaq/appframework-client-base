using AppFramework.Hardware.Abstractions;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// <see cref="HardwareDeviceBase"/> 的 ConnectedAt/LastDisconnectedAt 记账收敛回归测试：
/// 复现"PLC 经读写路径自愈重连（子类直接 SetState(Connected)）后，底部连接灯卡片与
/// 设备主页卡片无连接时间/运行时间"的缺陷——过去只有 ConnectAsync 模板记 ConnectedAt，
/// SetState/DisconnectAsync 跨态收敛不记账。锁定接口契约：
/// 进入 Connected 记新会话时间；离开 Connected 时 ConnectedAt 归 null 并记 LastDisconnectedAt。
/// 纯内存设备假类，无需硬件/网络/UI。
/// </summary>
public sealed class HardwareDeviceBaseConnectedAtTests
{
    /// <summary>最小假设备：连接结果可配；<see cref="ForceState"/> 模拟子类读写路径自愈式 SetState。</summary>
    private sealed class StubDevice : HardwareDeviceBase
    {
        public StubDevice()
            : base("Stub", "TestType", "TestDisplay", HardwareCategory.Plc)
        {
        }

        public bool ConnectResult { get; set; } = true;

        public void ForceState(HardwareConnectionState state) => SetState(state);

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
            => Task.FromResult(ConnectResult);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    [Fact]
    public async Task ConnectAsync_Success_RecordsConnectedAt()
    {
        var device = new StubDevice();

        bool ok = await device.ConnectAsync();

        Assert.True(ok);
        Assert.NotNull(device.ConnectedAt);
    }

    [Fact]
    public async Task ConnectAsync_Failure_LeavesConnectedAtNull()
    {
        var device = new StubDevice { ConnectResult = false };

        bool ok = await device.ConnectAsync();

        Assert.False(ok);
        Assert.Null(device.ConnectedAt);
    }

    [Fact]
    public void SetState_EnterConnected_FromError_RecordsConnectedAt()
    {
        // 复现场景：启动连接失败后由读写闸门探活自愈——子类直接 SetState(Connected)，
        // 此前不经过 ConnectAsync 模板，ConnectedAt 恒为 null → 卡片"连接时间/运行时间"显示 —
        var device = new StubDevice();
        device.ForceState(HardwareConnectionState.Error);

        device.ForceState(HardwareConnectionState.Connected);

        Assert.NotNull(device.ConnectedAt);
    }

    [Fact]
    public async Task SetState_LeaveConnected_ToError_ClearsConnectedAt_AndRecordsDisconnectedAt()
    {
        var device = new StubDevice();
        await device.ConnectAsync();
        Assert.NotNull(device.ConnectedAt);

        device.ForceState(HardwareConnectionState.Error);

        Assert.Null(device.ConnectedAt); // 接口契约：未连接时为 null
        Assert.NotNull(device.LastDisconnectedAt);
    }

    [Fact]
    public async Task DisconnectAsync_ClearsConnectedAt()
    {
        var device = new StubDevice();
        await device.ConnectAsync();

        await device.DisconnectAsync();

        Assert.Null(device.ConnectedAt);
        Assert.NotNull(device.LastDisconnectedAt);
    }

    [Fact]
    public async Task SetState_StayConnected_DoesNotRestartSessionClock()
    {
        // 读写路径每笔成功都幂等调用 SetState(Connected)：不得反复刷新会话起点，
        // 否则"运行时间"永远接近 0
        var device = new StubDevice();
        await device.ConnectAsync();
        DateTimeOffset first = device.ConnectedAt!.Value;

        device.ForceState(HardwareConnectionState.Connected);

        Assert.Equal(first, device.ConnectedAt);
    }
}
