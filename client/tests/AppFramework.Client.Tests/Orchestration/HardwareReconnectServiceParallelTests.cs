using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;
using AppFramework.Orchestration.Hardware;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// C1 并行化改造回归测试：验证 <see cref="HardwareReconnectService"/> 心跳/重连并发正确性。
///
/// 测试策略：直接调用 internal <see cref="HardwareReconnectService.RunHeartbeatPassAsync"/> /
/// <see cref="HardwareReconnectService.RunReconnectPassAsync"/>（经 InternalsVisibleTo 开放），
/// 用可控 <see cref="ParallelProbeDevice"/> 验证并发执行时字典更新、断连触发、退避调度
/// 均与串行版本行为一致。不启动主循环（无需等待 tick 间隔）。
/// </summary>
public sealed class HardwareReconnectServiceParallelTests
{
    // ─────────────────────────────────────────────────────────────────────────
    // 心跳探测
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunHeartbeatPassAsync_AllConnectedDevicesWithActiveProbe_EachProbedOnce()
    {
        // Arrange
        var d1 = new ParallelProbeDevice("Dev1", probeResult: true);
        var d2 = new ParallelProbeDevice("Dev2", probeResult: true);
        var d3 = new ParallelProbeDevice("Dev3", probeResult: true);
        // d4: ProbeMode = None，不参与心跳
        var d4 = new ParallelProbeDevice("Dev4", probeResult: true, probeMode: HeartbeatProbeMode.None);
        // d5: 未连接，不参与
        var d5 = new ParallelProbeDevice("Dev5", probeResult: true, connected: false);

        var registry = new FakeRegistry([d1, d2, d3, d4, d5]);
        var svc = new HardwareReconnectService(registry);

        // Act
        await svc.RunHeartbeatPassAsync(CancellationToken.None);

        // Assert: d1/d2/d3 各探测 1 次，d4/d5 不被探测
        Assert.Equal(1, Volatile.Read(ref d1.ProbeCount));
        Assert.Equal(1, Volatile.Read(ref d2.ProbeCount));
        Assert.Equal(1, Volatile.Read(ref d3.ProbeCount));
        Assert.Equal(0, Volatile.Read(ref d4.ProbeCount));
        Assert.Equal(0, Volatile.Read(ref d5.ProbeCount));
    }

    [Fact]
    public async Task RunHeartbeatPassAsync_AllProbesFail_EachDeviceFailureCountIsOne()
    {
        var d1 = new ParallelProbeDevice("Dev1", probeResult: false);
        var d2 = new ParallelProbeDevice("Dev2", probeResult: false);

        var registry = new FakeRegistry([d1, d2]);
        var svc = new HardwareReconnectService(registry);

        await svc.RunHeartbeatPassAsync(CancellationToken.None);

        // 两个设备各失败 1 次，尚未达到阈值（3 次），不触发 Disconnect
        var snapshot = svc.HeartbeatFailureSnapshot;
        Assert.Equal(1, snapshot[$"Plc:Dev1"]);
        Assert.Equal(1, snapshot[$"Plc:Dev2"]);
        Assert.Equal(0, Volatile.Read(ref d1.DisconnectCount));
    }

    [Fact]
    public async Task RunHeartbeatPassAsync_ThresholdConsecutiveFails_DisconnectCalledOnce()
    {
        var d1 = new ParallelProbeDevice("Dev1", probeResult: false);
        var registry = new FakeRegistry([d1]);
        var svc = new HardwareReconnectService(registry);

        // 跑 3 轮，每轮 d1 探测失败，第 3 轮触发断连
        await svc.RunHeartbeatPassAsync(CancellationToken.None);
        await svc.RunHeartbeatPassAsync(CancellationToken.None);
        await svc.RunHeartbeatPassAsync(CancellationToken.None);

        Assert.Equal(1, Volatile.Read(ref d1.DisconnectCount));
        // 断连后该设备失败计数应被清除
        Assert.False(svc.HeartbeatFailureSnapshot.ContainsKey("Plc:Dev1"));
    }

    [Fact]
    public async Task RunHeartbeatPassAsync_ProbeSucceedsAfterPartialFailures_ResetsCounter()
    {
        var d1 = new ParallelProbeDevice("Dev1", probeResult: false);
        var registry = new FakeRegistry([d1]);
        var svc = new HardwareReconnectService(registry);

        // 失败 2 次
        await svc.RunHeartbeatPassAsync(CancellationToken.None);
        await svc.RunHeartbeatPassAsync(CancellationToken.None);
        Assert.Equal(2, svc.HeartbeatFailureSnapshot["Plc:Dev1"]);

        // 恢复成功 → 计数归零
        d1.ProbeResult = true;
        await svc.RunHeartbeatPassAsync(CancellationToken.None);
        Assert.False(svc.HeartbeatFailureSnapshot.ContainsKey("Plc:Dev1"));
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 自动重连
    // ─────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task RunReconnectPassAsync_AllDisconnectedAutoReconnectDevices_AllConnectAttempted()
    {
        var d1 = new ParallelProbeDevice("Dev1", connectResult: true, connected: false) { AutoReconnect = true };
        var d2 = new ParallelProbeDevice("Dev2", connectResult: false, connected: false) { AutoReconnect = true };
        var d3 = new ParallelProbeDevice("Dev3", connectResult: true, connected: false) { AutoReconnect = false }; // 不参与

        var registry = new FakeRegistry([d1, d2, d3]);
        var svc = new HardwareReconnectService(registry);

        await svc.RunReconnectPassAsync();

        Assert.Equal(1, Volatile.Read(ref d1.ConnectCount));
        Assert.Equal(1, Volatile.Read(ref d2.ConnectCount));
        Assert.Equal(0, Volatile.Read(ref d3.ConnectCount)); // AutoReconnect = false，跳过
    }

    [Fact]
    public async Task RunReconnectPassAsync_ConnectedDevice_BackoffStateCleared()
    {
        var d1 = new ParallelProbeDevice("Dev1", probeResult: false); // already connected
        d1.ForceState(HardwareConnectionState.Connected);

        var registry = new FakeRegistry([d1]);
        var svc = new HardwareReconnectService(registry);

        // 先失败一次制造退避状态
        d1.ForceState(HardwareConnectionState.Disconnected);
        d1.AutoReconnect = true;
        await svc.RunReconnectPassAsync(); // d1.ConnectAsync 返回 false（默认）→ 设置退避

        // 再手动连接成功
        d1.ForceState(HardwareConnectionState.Connected);
        await svc.RunReconnectPassAsync();

        // 已连接状态应清除退避：第二次 RunReconnectPassAsync 不应再调用 ConnectAsync
        Assert.Equal(1, Volatile.Read(ref d1.ConnectCount));
    }

    [Fact]
    public async Task RunReconnectPassAsync_MultipleDevicesFailConcurrently_EachGetsBackoffScheduled()
    {
        var d1 = new ParallelProbeDevice("Dev1", connectResult: false, connected: false) { AutoReconnect = true };
        var d2 = new ParallelProbeDevice("Dev2", connectResult: false, connected: false) { AutoReconnect = true };

        var registry = new FakeRegistry([d1, d2]);
        var svc = new HardwareReconnectService(registry);

        // 跑两次重连：第一次连接失败设退避；第二次仍在退避等待期，应跳过
        await svc.RunReconnectPassAsync();
        int count1 = Volatile.Read(ref d1.ConnectCount);
        await svc.RunReconnectPassAsync(); // 未到退避时间，d1/d2 应不再尝试

        Assert.Equal(1, count1);
        Assert.Equal(1, Volatile.Read(ref d1.ConnectCount)); // 仍为 1，因退避未到期
    }

    // ─────────────────────────────────────────────────────────────────────────
    // 辅助类
    // ─────────────────────────────────────────────────────────────────────────

    /// <summary>
    /// 可控并发测试设备：基于 <see cref="HardwareDeviceBase"/>，可配置探测结果与连接结果，
    /// 并记录各操作调用次数（使用 <see cref="Interlocked"/> 保证多线程计数准确）。
    /// </summary>
    private sealed class ParallelProbeDevice : HardwareDeviceBase
    {
        public int ProbeCount;
        public int ConnectCount;
        public int DisconnectCount;

        public volatile bool ProbeResult;
        private readonly bool _connectResult;
        private readonly HeartbeatProbeMode _probeMode;

        public ParallelProbeDevice(
            string name,
            bool probeResult = true,
            bool connectResult = false,
            bool connected = true,
            HeartbeatProbeMode probeMode = HeartbeatProbeMode.ActiveProbe)
            : base(name, "TestType", "TestDisplay", HardwareCategory.Plc)
        {
            ProbeResult = probeResult;
            _connectResult = connectResult;
            _probeMode = probeMode;
            if (connected)
            {
                ForceState(HardwareConnectionState.Connected);
            }
        }

        public override HeartbeatProbeMode ProbeMode => _probeMode;

        public void ForceState(HardwareConnectionState state) => SetState(state);

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref ConnectCount);
            return Task.FromResult(_connectResult);
        }

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref DisconnectCount);
            return Task.CompletedTask;
        }

        protected override Task<bool> OnProbeAliveAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref ProbeCount);
            return Task.FromResult(ProbeResult);
        }
    }

    /// <summary>极简 <see cref="IHardwareRegistry"/> 实现，直接向 Devices 返回固定列表。</summary>
    private sealed class FakeRegistry : IHardwareRegistry
    {
        private readonly List<IHardwareDevice> _devices;

        public FakeRegistry(IReadOnlyList<IHardwareDevice> devices) => _devices = [.. devices];

        public IReadOnlyList<IHardwareDevice> Devices => _devices.AsReadOnly();

        public event EventHandler<IHardwareDevice>? DeviceAdded { add { } remove { } }
        public event EventHandler<IHardwareDevice>? DeviceRemoved { add { } remove { } }

        public void Register(IHardwareDevice device) => _devices.Add(device);
        public bool Unregister(HardwareCategory category, string name) => false;
        public IHardwareDevice? Get(HardwareCategory category, string name)
            => _devices.FirstOrDefault(d => d.Category == category && d.Name == name);
    }
}
