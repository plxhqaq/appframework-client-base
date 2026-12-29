// ============================================================================
//  文件：HardwareBootstrapServoPressParameterSyncTests.cs
//  说明：硬件热重载对压机参数段（ParametersJson）的同步护栏——
//        指纹只覆盖连接参数，单位等软件侧设置全在 ParametersJson 内；
//        「未变更」分支必须把保存后的参数段整体热替换到 live 设备，
//        否则 ServoPressContext.StationSection 永不失效，主页/调试页保存后仍按旧单位显示。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Orchestration.Hardware;

namespace AppFramework.Client.Tests.Orchestration;

public sealed class HardwareBootstrapServoPressParameterSyncTests
{
    [Fact]
    public void ChangedParametersJson_IsSyncedOntoLiveDevice()
    {
        FakeServoPressDevice device = new() { ParametersJson = """{"PressureUnitMode":1}""" };
        ServoPressInstanceConfig config = new()
        {
            Name = device.Name,
            TypeId = device.TypeId,
            ParametersJson = """{"PressureUnitMode":2,"CustomPressureUnitName":"kN","CustomPressureUnitFactor":0.00980665}""",
        };

        Assert.True(HardwareBootstrapService.TrySyncServoPressParametersJson(device, config));
        Assert.Equal(config.ParametersJson, device.ParametersJson);
    }

    [Fact]
    public void UnchangedParametersJson_IsNotRewritten()
    {
        string json = """{"PressureUnitMode":0}""";
        FakeServoPressDevice device = new() { ParametersJson = json };
        ServoPressInstanceConfig config = new() { ParametersJson = json };

        Assert.False(HardwareBootstrapService.TrySyncServoPressParametersJson(device, config));
        // 同内容不得换引用：StationSection 按引用失效，重写会引发无谓的段重载与单位 Changed 抖动
        Assert.Same(json, device.ParametersJson);
    }

    [Fact]
    public void NonServoPressDeviceOrMissingConfig_IsIgnored()
    {
        FakePlainDevice collector = new(HardwareCategory.Collector);
        ServoPressInstanceConfig config = new() { ParametersJson = "x" };
        Assert.False(HardwareBootstrapService.TrySyncServoPressParametersJson(collector, config));

        FakeServoPressDevice servo = new() { ParametersJson = "a" };
        Assert.False(HardwareBootstrapService.TrySyncServoPressParametersJson(servo, null));
        Assert.Equal("a", servo.ParametersJson);
    }

    private sealed class FakeServoPressDevice : IServoPressDevice
    {
        public string ParametersJson { get; set; } = string.Empty;
        public string Name => "Press1";
        public string TypeId => "XinjeHpfServoPress";
        public string DisplayTypeKey => "HSW_PluginXinjeHpfServoPress";
        public HardwareCategory Category => HardwareCategory.ServoPress;
        public HardwareConnectionState State => HardwareConnectionState.Disconnected;
        public DateTimeOffset? ConnectedAt => null;
        public DateTimeOffset? LastDisconnectedAt => null;
        public DateTimeOffset? LastHeartbeatOkAt => null;
        public bool AutoStart { get; set; }
        public bool AutoReconnect { get; set; }
        public int ReconnectIntervalSeconds { get; set; }
        public HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.None;
        public AppFramework.Hardware.Addressing.IHardwareAddressProvider? CommAddresses => null;
        public IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot => [];
        public IReadOnlyList<HardwareLogEntry> LogEntries => [];
        public event EventHandler<HardwareStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<HardwareLogEntry>? LogAppended { add { } remove { } }
        public IServoPressTransport Transport => null!;
        public Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }

    private sealed class FakePlainDevice(HardwareCategory category) : IHardwareDevice
    {
        public string Name => "Plain1";
        public string TypeId => "TestType";
        public string DisplayTypeKey => "TestDisplay";
        public HardwareCategory Category => category;
        public HardwareConnectionState State => HardwareConnectionState.Disconnected;
        public DateTimeOffset? ConnectedAt => null;
        public DateTimeOffset? LastDisconnectedAt => null;
        public DateTimeOffset? LastHeartbeatOkAt => null;
        public bool AutoStart { get; set; }
        public bool AutoReconnect { get; set; }
        public int ReconnectIntervalSeconds { get; set; }
        public HeartbeatProbeMode ProbeMode => HeartbeatProbeMode.None;
        public AppFramework.Hardware.Addressing.IHardwareAddressProvider? CommAddresses => null;
        public IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot => [];
        public IReadOnlyList<HardwareLogEntry> LogEntries => [];
        public event EventHandler<HardwareStateChangedEventArgs>? StateChanged { add { } remove { } }
        public event EventHandler<HardwareLogEntry>? LogAppended { add { } remove { } }
        public Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> ConnectAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task DisconnectAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void Dispose() { }
    }
}
