using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Keyence.Models;
using AppFramework.Hardware.PLC.Plugins;

namespace AppFramework.Hardware.PLC.Keyence.Plugins;

/// <summary>基恩士 MC 协议 PLC 插件描述符（静态单例，App 层插件数组挂接用）。</summary>
public sealed class KeyenceMcPlcPlugin : IPlcPluginDescriptor
{
    /// <summary>插件单例（App 层插件数组挂接用）</summary>
    public static KeyenceMcPlcPlugin Instance { get; } = new();

    private KeyenceMcPlcPlugin()
    {
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.KeyenceMc;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginKeyenceMc";

    /// <inheritdoc />
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new ConnectionPropertyDescriptor
        {
            Key = "IpAddress",
            DisplayNameKey = "CSV_IPAddress",
            DefaultValue = "192.168.0.10"
        },
        new ConnectionPropertyDescriptor
        {
            Key = "Port",
            DisplayNameKey = "CSV_Port",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "5000",
            Min = 1,
            Max = 65535
        },
        new ConnectionPropertyDescriptor
        {
            Key = "HeartbeatAddress",
            DisplayNameKey = "HSW_HeartbeatAddress",
            TooltipKey = "HSW_HeartbeatAddressTip",
            DefaultValue = "DM3000"
        },
        new ConnectionPropertyDescriptor
        {
            Key = "HeartbeatWriteAddress",
            DisplayNameKey = "HSW_HeartbeatReplyAddress",
            DefaultValue = "DM3002"
        },
        new ConnectionPropertyDescriptor
        {
            Key = "ConnectTimeoutMs",
            DisplayNameKey = "HSW_ConnectTimeout",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "1000",
            Min = 100,
            Max = 60000
        },
        new ConnectionPropertyDescriptor
        {
            Key = "ReceiveTimeoutMs",
            DisplayNameKey = "HSW_ReceiveTimeout",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "1000",
            Min = 100,
            Max = 60000
        }
    ];

    /// <inheritdoc />
    public IPlcClient CreatePlc(IServiceProvider services, PlcConnectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        var options = new KeyenceMcPlcOptions
        {
            Name = config.Name,
            IpAddress = GetString(config, "IpAddress"),
            Port = GetInt(config, "Port"),
            HeartbeatAddress = GetString(config, "HeartbeatAddress"),
            HeartbeatWriteAddress = GetString(config, "HeartbeatWriteAddress"),
            ConnectTimeoutMs = GetInt(config, "ConnectTimeoutMs"),
            ReceiveTimeoutMs = GetInt(config, "ReceiveTimeoutMs")
        };

        var client = new KeyenceMcPlcClient(options);

        // 只读配置快照（设备主页配置参数区展示）
        client.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));

        return client;
    }

    /// <summary>按描述符读取字符串参数（缺失/空白回退默认值）</summary>
    private string GetString(PlcConnectionConfig config, string key)
    {
        ConnectionPropertyDescriptor descriptor = ConnectionProperties.First(p => p.Key == key);
        return config.Settings.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : descriptor.DefaultValue;
    }

    /// <summary>按描述符读取整型参数（缺失/非法回退默认值）</summary>
    private int GetInt(PlcConnectionConfig config, string key)
    {
        ConnectionPropertyDescriptor descriptor = ConnectionProperties.First(p => p.Key == key);
        return config.Settings.TryGetValue(key, out string? value) && int.TryParse(value, out int parsed)
            ? parsed
            : int.Parse(descriptor.DefaultValue);
    }
}
