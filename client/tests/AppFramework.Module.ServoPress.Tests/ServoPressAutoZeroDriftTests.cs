// ============================================================================
//  文件：ServoPressAutoZeroDriftTests.cs
//  说明：运行结束后延迟自动零漂校正（CompletedState.ExecuteAsync）测试：
//        开启后延迟到点发 F3-09（8969）1→0 脉冲；未开启不动作；离开完成态取消不补发。
// ============================================================================

using System.Text.Json;
using AppFramework.Core.Config.Service;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;
using AppFramework.Module.ServoPress.States;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressAutoZeroDriftTests
{
    [Fact]
    public async Task CompletedState_PulsesZeroDriftAfterConfiguredDelay()
    {
        (ServoPressContext context, FakeServoPressTransport transport) = CreateContext(enabled: true, delayMs: 20, pulseMs: 10);
        CompletedState state = new(context);

        await state.ExecuteAsync(null!, CancellationToken.None);

        (int Start, ushort[] Values)[] writes = transport.WriteBlockLog.Where(w => w.Start == ServoPressPlcAddresses.ZeroDriftCorrectionSoftware).ToArray();
        Assert.Equal(2, writes.Length);
        Assert.Equal([1], writes[0].Values);
        Assert.Equal([0], writes[1].Values);
    }

    [Fact]
    public async Task CompletedState_SkipsZeroDriftWhenDisabled()
    {
        (ServoPressContext context, FakeServoPressTransport transport) = CreateContext(enabled: false, delayMs: 0, pulseMs: 10);
        CompletedState state = new(context);

        await state.ExecuteAsync(null!, CancellationToken.None);

        Assert.Empty(transport.WriteBlockLog);
    }

    [Fact]
    public async Task CompletedState_CancelsPendingZeroDriftLeavingCompleted()
    {
        (ServoPressContext context, FakeServoPressTransport transport) = CreateContext(enabled: true, delayMs: 500, pulseMs: 10);
        CompletedState state = new(context);
        using CancellationTokenSource cts = new(30);

        await state.ExecuteAsync(null!, cts.Token);

        Assert.Empty(transport.WriteBlockLog);
    }

    private static (ServoPressContext Context, FakeServoPressTransport Transport) CreateContext(bool enabled, int delayMs, int pulseMs)
    {
        ServoPressStationSection section = ServoPressStationSection.CreateDefault();
        section.AutoZeroDriftEnabled = enabled;
        section.AutoZeroDriftDelayMs = delayMs;
        section.TriggerPulseMs = pulseMs;

        FakeServoPressTransport transport = new();
        FakeServoPressDevice device = new(transport, "Press1")
        {
            ParametersJson = JsonSerializer.Serialize(section)
        };
        FakeHardwareRegistry registry = new(device);
        ServoPressContext context = new(
            stationNumber: 1,
            stationName: "Station1",
            profileName: string.Empty,
            plcClientName: null,
            servoPressName: "Press1",
            plcManager: new FakePlcManager(),
            configManager: ConfigManager.Instance,
            hardwareRegistry: registry);
        return (context, transport);
    }

    private sealed class FakePlcManager : IPlcManager
    {
        public IPlcClient Get(string name) => throw new NotSupportedException();
        public IPlcClient? GetOrDefault(string name) => null;
        public IReadOnlyDictionary<string, IPlcClient> GetAll() => new Dictionary<string, IPlcClient>();
        public Task ConnectAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DisconnectAllAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeHardwareRegistry(IHardwareDevice device) : IHardwareRegistry
    {
        public IReadOnlyList<IHardwareDevice> Devices { get; } = [device];
        public event EventHandler<IHardwareDevice>? DeviceAdded { add { } remove { } }
        public event EventHandler<IHardwareDevice>? DeviceRemoved { add { } remove { } }
        public void Register(IHardwareDevice item) { }
        public bool Unregister(HardwareCategory category, string name) => false;
        public IHardwareDevice? Get(HardwareCategory category, string name) =>
            Devices.FirstOrDefault(d => d.Category == category && d.Name == name);
    }
}
