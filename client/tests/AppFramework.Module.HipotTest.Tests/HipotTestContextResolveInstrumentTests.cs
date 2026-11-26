using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;

namespace AppFramework.Module.HipotTest.Tests;

/// <summary>
/// 工位上下文仪表解析 <see cref="HipotTestContext.ResolveInstrument"/> 的按绑定名行为断言。
///
/// 为什么值得测：工位绑定仪器实例（StationHardwareConfig.InstrumentName）后，
/// 「绑定名 + TypeId=TH9110」是仪表解析的唯一入口：
///  · 命中必须返回绑定表而非首台（多工位多表时不串台）；
///  · 同名但类型不符的设备不得被选中（双重校验）；
///  · 未绑定/绑定失效回退首台（兼容旧配置），无表返回 null（调用方降级提示）。
/// 纯内存：FakeRegistry 固定设备清单 + HardwareDeviceBase 假仪表，不建物理连接。
/// </summary>
public sealed class HipotTestContextResolveInstrumentTests
{
    private static HipotTestContext CreateContext(string instrumentName, params IHardwareDevice[] devices)
        => new(1, "Station1", string.Empty, instrumentName, new FakeRegistry(devices));

    [Fact]
    public void BoundNameHit_ReturnsBoundInstrument()
    {
        FakeInstrument first = new("TH9110-1", HardwareDeviceTypes.TH9110);
        FakeInstrument second = new("TH9110-2", HardwareDeviceTypes.TH9110);

        IInstrumentDevice? resolved = CreateContext("TH9110-2", first, second).ResolveInstrument();

        Assert.Same(second, resolved);
    }

    [Fact]
    public void BoundName_CaseInsensitive()
    {
        FakeInstrument first = new("TH9110-1", HardwareDeviceTypes.TH9110);
        FakeInstrument second = new("TH9110-2", HardwareDeviceTypes.TH9110);

        IInstrumentDevice? resolved = CreateContext("th9110-2", first, second).ResolveInstrument();

        Assert.Same(second, resolved);
    }

    [Fact]
    public void BoundNameMissing_FallsBackToFirstTh9110()
    {
        FakeInstrument first = new("TH9110-1", HardwareDeviceTypes.TH9110);
        FakeInstrument second = new("TH9110-2", HardwareDeviceTypes.TH9110);

        IInstrumentDevice? resolved = CreateContext("Ghost", first, second).ResolveInstrument();

        Assert.Same(first, resolved);
    }

    [Fact]
    public void Unbound_SingleInstrument_ReturnsIt()
    {
        FakeInstrument only = new("TH9110-1", HardwareDeviceTypes.TH9110);

        IInstrumentDevice? resolved = CreateContext(string.Empty, only).ResolveInstrument();

        Assert.Same(only, resolved);
    }

    [Fact]
    public void Unbound_MultipleInstruments_ReturnsFirst()
    {
        FakeInstrument first = new("TH9110-1", HardwareDeviceTypes.TH9110);
        FakeInstrument second = new("TH9110-2", HardwareDeviceTypes.TH9110);

        IInstrumentDevice? resolved = CreateContext(string.Empty, first, second).ResolveInstrument();

        Assert.Same(first, resolved);
    }

    [Fact]
    public void BoundNameMatchesNonTh9110Device_NotSelected_FallsBackToTh9110()
    {
        // 同名设备类型不符（未来新增其他仪器类型可能复用名称）：双重校验拒绝命中，回退首台 TH9110
        FakeInstrument other = new("TH9110-1", "OtherInstrument");
        FakeInstrument th = new("TH9110-2", HardwareDeviceTypes.TH9110);

        IInstrumentDevice? resolved = CreateContext("TH9110-1", other, th).ResolveInstrument();

        Assert.Same(th, resolved);
    }

    [Fact]
    public void NoTh9110Registered_ReturnsNull()
    {
        FakeInstrument other = new("Other-1", "OtherInstrument");

        Assert.Null(CreateContext("Other-1", other).ResolveInstrument());
    }

    [Fact]
    public void EmptyRegistry_ReturnsNull()
        => Assert.Null(CreateContext("TH9110-1").ResolveInstrument());

    /// <summary>基于 HardwareDeviceBase 的假仪表（仅承载名称/类型/类别，命令面不被解析逻辑触碰）。</summary>
    private sealed class FakeInstrument : HardwareDeviceBase, IInstrumentDevice
    {
        public FakeInstrument(string name, string typeId)
            : base(name, typeId, "TEST_Display", HardwareCategory.Instrument)
        {
        }

        protected override Task<bool> OnConnectCoreAsync(CancellationToken cancellationToken)
            => Task.FromResult(true);

        protected override Task OnDisconnectCoreAsync(CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<string> QueryAsync(string command, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("解析逻辑不应发送命令");

        public Task SendAsync(string command, CancellationToken cancellationToken = default)
            => throw new NotSupportedException("解析逻辑不应发送命令");

        public event EventHandler<InstrumentDataReceivedEventArgs>? DataReceived
        {
            add { }
            remove { }
        }
    }

    /// <summary>极简注册表：Devices 返回固定清单（与既有测试基建同构）。</summary>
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
