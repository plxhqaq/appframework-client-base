using System.Reflection;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Manager;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Manager;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// G5-2（C1）硬件唯一事实源与释放归属测试。锁定：
/// <list type="bullet">
/// <item><see cref="HardwareRegistry"/> 作为唯一释放所有者：按注册逆序断开+释放、幂等、已移除项不再被释放；</item>
/// <item>类别管理器（<see cref="PlcManager"/> / <see cref="DataCollectorManager"/>）降级为注册表之上的只读视图：
/// 读穿透注册表、不再自持存储、不再实现 <see cref="IDisposable"/>（不重复释放）。</item>
/// </list>
/// 均为纯容器语义（假设备无真实 IO），可本地确定性验证；三类退出路径的最终断连时序交真机冒烟。
/// </summary>
public sealed class HardwareRegistryOwnershipTests
{
    /// <summary>记录释放/断开顺序的收集器（每用例新建）。</summary>
    private sealed class Recorder
    {
        public List<string> DisposeOrder { get; } = [];
        public Dictionary<string, int> DisconnectCounts { get; } = new();
    }

    /// <summary>最小假设备：Dispose 时登记名字，断开计数（经 HardwareDeviceBase 模板调 OnDisconnectCoreAsync）。</summary>
    private sealed class FakeDevice : HardwareDeviceBase
    {
        private readonly Recorder _recorder;
        public FakeDevice(string name, HardwareCategory category, Recorder recorder)
            : base(name, "TestType", "TestDisplay", category) => _recorder = recorder;
        public void ForceState(HardwareConnectionState state) => SetState(state);
        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
        {
            _recorder.DisconnectCounts[Name] = _recorder.DisconnectCounts.TryGetValue(Name, out int n) ? n + 1 : 1;
            return Task.CompletedTask;
        }
        protected override void Dispose(bool disposing) => _recorder.DisposeOrder.Add(Name);
    }

    private sealed class FakeCollector : HardwareDeviceBase, IDataCollector
    {
        public FakeCollector(string name) : base(name, "TestType", "TestDisplay", HardwareCategory.Collector) { }
        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        protected override void Dispose(bool disposing) { }
    }

    private sealed class FakePlcClient : HardwareDeviceBase, IPlcClient
    {
        public FakePlcClient(string name) : base(name, "TestType", "TestDisplay", HardwareCategory.Plc) { }
        public bool IsConnected => State == HardwareConnectionState.Connected;
        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken) => Task.FromResult(true);
        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        protected override void Dispose(bool disposing) { }
        public Task<T> ReadAsync<T>(string address, CancellationToken ct = default) => throw new NotSupportedException();
        public Task WriteAsync<T>(string address, T value, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<bool[]> ReadBitsAsync(string address, int count, CancellationToken ct = default) => throw new NotSupportedException();
        public Task WriteBitAsync(string address, bool value, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<string, object>> ReadManyAsync(IEnumerable<string> addresses, CancellationToken ct = default) => throw new NotSupportedException();
        public Task StartJogAsync(string s, string d, float speed, CancellationToken ct = default) => throw new NotSupportedException();
        public Task StopJogAsync(string directionAddress, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetAxisResetAsync(string resetAddress, bool active, CancellationToken ct = default) => throw new NotSupportedException();
        public Task ResetAlarmAsync(string alarmAddress, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ushort> ToggleAutoManualAsync(string a, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<ushort> ToggleShieldingAsync(string a, CancellationToken ct = default) => throw new NotSupportedException();
        public Task SetZeroPointAsync(string now, string zero, CancellationToken ct = default) => throw new NotSupportedException();
    }

    // ───────────────────────── 释放归属：唯一所有者 + 逆序 ─────────────────────────

    [Fact]
    public void Dispose_ReleasesDevicesInReverseRegistrationOrder()
    {
        Recorder rec = new();
        HardwareRegistry registry = new();
        registry.Register(new FakeDevice("A", HardwareCategory.Other, rec));
        registry.Register(new FakeDevice("B", HardwareCategory.Other, rec));
        registry.Register(new FakeDevice("C", HardwareCategory.Other, rec));

        registry.Dispose();

        Assert.Equal(["C", "B", "A"], rec.DisposeOrder);
    }

    [Fact]
    public void Dispose_ConnectedDevice_DisconnectedBeforeDisposed()
    {
        Recorder rec = new();
        HardwareRegistry registry = new();
        FakeDevice d = new("P1", HardwareCategory.Other, rec);
        d.ForceState(HardwareConnectionState.Connected);
        registry.Register(d);

        registry.Dispose();

        Assert.Equal(["P1"], rec.DisposeOrder);
        Assert.Equal(1, rec.DisconnectCounts["P1"]);
    }

    [Fact]
    public void Dispose_Idempotent_EachDeviceDisposedOnce()
    {
        Recorder rec = new();
        HardwareRegistry registry = new();
        registry.Register(new FakeDevice("A", HardwareCategory.Other, rec));
        registry.Register(new FakeDevice("B", HardwareCategory.Other, rec));

        registry.Dispose();
        registry.Dispose();

        Assert.Equal(["B", "A"], rec.DisposeOrder);
    }

    [Fact]
    public void Dispose_SkipsAlreadyUnregisteredDevice()
    {
        Recorder rec = new();
        HardwareRegistry registry = new();
        registry.Register(new FakeDevice("A", HardwareCategory.Other, rec));
        registry.Register(new FakeDevice("B", HardwareCategory.Other, rec));

        registry.Unregister(HardwareCategory.Other, "A"); // 热重载移除：脱离所有权
        registry.Dispose();

        Assert.Equal(["B"], rec.DisposeOrder);
    }

    [Fact]
    public void Register_AfterDispose_ThrowsObjectDisposed()
    {
        Recorder rec = new();
        HardwareRegistry registry = new();
        registry.Dispose();

        Assert.Throws<ObjectDisposedException>(
            () => registry.Register(new FakeDevice("A", HardwareCategory.Other, rec)));
    }

    // ───────────────────────── 类别管理器：只读视图、不持有 ─────────────────────────

    [Fact]
    public void PlcManager_ReadsThroughRegistry()
    {
        HardwareRegistry registry = new();
        PlcManager manager = new(registry);
        FakePlcClient plc = new("Plc1");
        registry.Register(plc);

        Assert.Same(plc, manager.Get("Plc1"));
        Assert.Same(plc, manager.GetOrDefault("PLC1"));
        Assert.Single(manager.GetAll());

        registry.Unregister(HardwareCategory.Plc, "Plc1");
        Assert.Null(manager.GetOrDefault("Plc1"));
        Assert.Empty(manager.GetAll());
    }

    [Fact]
    public void PlcManager_GetOrDefault_BlankName_ReturnsNull()
    {
        // 回归（现场缺陷）：分支裁剪/无 PLC 部署时工位 PLC 名解析为空串，热重绑调用 GetOrDefault("")，
        // 曾抛 ArgumentException 使整个工位重绑失败。空白名应按「未绑定」返回 null，与装配期口径一致。
        HardwareRegistry registry = new();
        PlcManager manager = new(registry);
        registry.Register(new FakePlcClient("Plc1"));

        Assert.Null(manager.GetOrDefault(string.Empty));
        Assert.Null(manager.GetOrDefault("   "));
    }

    [Fact]
    public void DataCollectorManager_ReadsThroughRegistry()
    {
        HardwareRegistry registry = new();
        DataCollectorManager manager = new(registry);
        FakeCollector collector = new("C1");
        registry.Register(collector);

        Assert.Same(collector, manager.GetCollector("C1"));
        Assert.Single(manager.Collectors);
        Assert.NotNull(manager.GetCollector<FakeCollector>("C1"));

        registry.Unregister(HardwareCategory.Collector, "C1");
        Assert.Null(manager.GetCollector("C1"));
        Assert.Empty(manager.Collectors);
    }

    [Fact]
    public void ViewManagers_AreNotDisposable_AndDependOnRegistry()
    {
        // 视图不再持有所有权：不实现 IDisposable，且构造函数注入 IHardwareRegistry
        Assert.False(typeof(IDisposable).IsAssignableFrom(typeof(PlcManager)));
        Assert.False(typeof(IDisposable).IsAssignableFrom(typeof(DataCollectorManager)));

        Assert.Contains(typeof(PlcManager).GetConstructors(),
            c => c.GetParameters().Any(p => p.ParameterType == typeof(IHardwareRegistry)));
        Assert.Contains(typeof(DataCollectorManager).GetConstructors(),
            c => c.GetParameters().Any(p => p.ParameterType == typeof(IHardwareRegistry)));
    }

    [Fact]
    public void ViewManagerInterfaces_NoLongerExposeWriteApi()
    {
        // G5-2：视图只查不写——IPlcManager / IDataCollectorManager 不再有 Register/Unregister
        string[] plcMembers = typeof(IPlcManager).GetMethods().Select(m => m.Name).ToArray();
        Assert.DoesNotContain("Register", plcMembers);
        Assert.DoesNotContain("Unregister", plcMembers);

        string[] collectorMembers = typeof(IDataCollectorManager).GetMethods().Select(m => m.Name).ToArray();
        Assert.DoesNotContain("RegisterCollector", collectorMembers);
        Assert.DoesNotContain("UnregisterCollector", collectorMembers);
    }
}
