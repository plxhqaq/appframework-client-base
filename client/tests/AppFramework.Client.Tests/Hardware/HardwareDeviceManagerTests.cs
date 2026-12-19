using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// G5-1 设备管理器泛型基类 <see cref="HardwareDeviceManager{TDevice}"/> 的纯行为测试：
/// 用假设备（<see cref="HardwareDeviceBase"/> 最小子类）+ 测试派生管理器，无需硬件 / UI / 数据库，
/// 锁定 Register/Unregister/Get/GetAll/Snapshot/ConnectAll/DisconnectAll/Dispose 的语义与逐类连接/断开判据。
/// </summary>
public sealed class HardwareDeviceManagerTests
{
    /// <summary>最小假设备：连接结果可配、记录尝试次数与释放标记，<see cref="ForceState"/> 用于铺设状态。</summary>
    private sealed class FakeDevice : HardwareDeviceBase
    {
        public FakeDevice(string name)
            : base(name, "TestType", "TestDisplay", HardwareCategory.Other)
        {
        }

        public bool ConnectResult { get; set; } = true;
        public bool ThrowOnConnect { get; set; }
        public int ConnectAttempts { get; private set; }
        public int DisconnectAttempts { get; private set; }
        public bool IsDisposed { get; private set; }

        public void ForceState(HardwareConnectionState state) => SetState(state);

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
        {
            ConnectAttempts++;
            if (ThrowOnConnect)
            {
                throw new InvalidOperationException("boom");
            }
            return Task.FromResult(ConnectResult);
        }

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
        {
            DisconnectAttempts++;
            return Task.CompletedTask;
        }

        protected override void Dispose(bool disposing) => IsDisposed = true;
    }

    /// <summary>暴露基类受保护成员的测试管理器；异常文案用简单工厂（不触达 LanguageManager，验证基类不依赖 Core）。</summary>
    private sealed class TestManager : HardwareDeviceManager<FakeDevice>
    {
        public void Register(FakeDevice device) =>
            base.Register(device, d => new InvalidOperationException("dup:" + d.Name));

        public new bool Unregister(string name) => base.Unregister(name);

        public FakeDevice Get(string name) => base.Get(name, n => new KeyNotFoundException("nf:" + n));

        public new FakeDevice? GetOrDefault(string name) => base.GetOrDefault(name);

        public new IReadOnlyDictionary<string, FakeDevice> GetAll() => base.GetAll();

        public new IReadOnlyList<FakeDevice> Snapshot() => base.Snapshot();

        public new Task ConnectAllAsync(CancellationToken cancellationToken = default) => base.ConnectAllAsync(cancellationToken);

        public new Task DisconnectAllAsync(CancellationToken cancellationToken = default) => base.DisconnectAllAsync(cancellationToken);

        public void Dispose() => DisposeAll(disconnectBeforeDispose: false);

        public void Dispose(bool disconnectFirst) => DisposeAll(disconnectFirst);
    }

    [Fact]
    public void Register_Then_Get_And_GetOrDefault_ReturnSameInstance()
    {
        var manager = new TestManager();
        var device = new FakeDevice("Plc1");

        manager.Register(device);

        Assert.Same(device, manager.Get("Plc1"));
        Assert.Same(device, manager.GetOrDefault("Plc1"));
    }

    [Fact]
    public void Register_DuplicateName_ThrowsFromFactory()
    {
        var manager = new TestManager();
        manager.Register(new FakeDevice("Plc1"));

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(
            () => manager.Register(new FakeDevice("PLC1"))); // OrdinalIgnoreCase：视为重名
        Assert.Equal("dup:PLC1", ex.Message);
    }

    [Fact]
    public void Register_Null_ThrowsArgumentNull()
    {
        var manager = new TestManager();
        Assert.Throws<ArgumentNullException>(() => manager.Register(null!));
    }

    [Fact]
    public void Get_Missing_Throws_GetOrDefault_Missing_ReturnsNull()
    {
        var manager = new TestManager();

        Assert.Throws<KeyNotFoundException>(() => manager.Get("Ghost"));
        Assert.Null(manager.GetOrDefault("Ghost"));
    }

    [Fact]
    public async Task Unregister_Existing_ReturnsTrue_AndDisconnectsConnectedDevice()
    {
        var manager = new TestManager();
        var device = new FakeDevice("Plc1");
        device.ForceState(HardwareConnectionState.Connected);
        manager.Register(device);

        bool removed = manager.Unregister("Plc1");

        Assert.True(removed);
        Assert.Null(manager.GetOrDefault("Plc1"));
        Assert.Equal(1, device.DisconnectAttempts); // 已连接 → 移除前先断开
        Assert.Equal(HardwareConnectionState.Disconnected, device.State);
        await Task.CompletedTask;
    }

    [Fact]
    public void Unregister_Missing_ReturnsFalse()
    {
        var manager = new TestManager();
        Assert.False(manager.Unregister("Ghost"));
    }

    [Fact]
    public void GetAll_ReflectsRegisteredDevices()
    {
        var manager = new TestManager();
        manager.Register(new FakeDevice("A"));
        manager.Register(new FakeDevice("B"));

        Assert.Equal(2, manager.GetAll().Count);
    }

    [Fact]
    public void Snapshot_IsDetachedCopy()
    {
        var manager = new TestManager();
        manager.Register(new FakeDevice("A"));
        IReadOnlyList<FakeDevice> snapshot = manager.Snapshot();

        manager.Register(new FakeDevice("B"));

        Assert.Single(snapshot); // 快照不随后续注册增长
        Assert.Equal(2, manager.GetAll().Count);
    }

    [Fact]
    public async Task ConnectAllAsync_ConnectsDisconnected_SkipsAlreadyConnected()
    {
        var manager = new TestManager();
        var disconnected = new FakeDevice("A"); // 默认 Disconnected
        var connected = new FakeDevice("B");
        connected.ForceState(HardwareConnectionState.Connected);
        manager.Register(disconnected);
        manager.Register(connected);

        await manager.ConnectAllAsync();

        Assert.Equal(1, disconnected.ConnectAttempts);
        Assert.Equal(HardwareConnectionState.Connected, disconnected.State);
        Assert.Equal(0, connected.ConnectAttempts); // 已连接不再重复连
    }

    [Fact]
    public async Task ConnectAllAsync_SkipsAutoStartFalse()
    {
        var manager = new TestManager();
        var manual = new FakeDevice("A") { AutoStart = false };
        var auto = new FakeDevice("B");
        manager.Register(manual);
        manager.Register(auto);

        await manager.ConnectAllAsync();

        Assert.Equal(0, manual.ConnectAttempts);
        Assert.Equal(HardwareConnectionState.Disconnected, manual.State);
        Assert.Equal(1, auto.ConnectAttempts);
        Assert.Equal(HardwareConnectionState.Connected, auto.State);
    }

    [Fact]
    public async Task ConnectAllAsync_ContinuesWhenOneDeviceFails()
    {
        var manager = new TestManager();
        var failing = new FakeDevice("A") { ThrowOnConnect = true };
        var healthy = new FakeDevice("B") { ConnectResult = true };
        manager.Register(failing);
        manager.Register(healthy);

        await manager.ConnectAllAsync();

        Assert.Equal(HardwareConnectionState.Error, failing.State); // 单设备失败转 Error
        Assert.Equal(1, healthy.ConnectAttempts);                    // 失败不中断整体流程
        Assert.Equal(HardwareConnectionState.Connected, healthy.State);
    }

    [Fact]
    public async Task DisconnectAllAsync_DisconnectsOnlyConnected()
    {
        var manager = new TestManager();
        var connected = new FakeDevice("A");
        connected.ForceState(HardwareConnectionState.Connected);
        var disconnected = new FakeDevice("B"); // 默认 Disconnected
        manager.Register(connected);
        manager.Register(disconnected);

        await manager.DisconnectAllAsync();

        Assert.Equal(1, connected.DisconnectAttempts);
        Assert.Equal(0, disconnected.DisconnectAttempts);
    }

    [Fact]
    public void Dispose_DisposesDevices_And_ThrowsOnLaterAccess()
    {
        var manager = new TestManager();
        var device = new FakeDevice("A");
        manager.Register(device);

        manager.Dispose();

        Assert.True(device.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => manager.GetOrDefault("A"));
    }

    [Fact]
    public void Dispose_WithDisconnectBeforeDispose_DisconnectsConnectedFirst()
    {
        var manager = new TestManager();
        var device = new FakeDevice("A");
        device.ForceState(HardwareConnectionState.Connected);
        manager.Register(device);

        manager.Dispose(disconnectFirst: true);

        Assert.Equal(1, device.DisconnectAttempts); // 采集器式释放：先断开
        Assert.True(device.IsDisposed);
    }
}
