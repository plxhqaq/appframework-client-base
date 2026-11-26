// ============================================================================
//  文件：ModbusTcpPlcPlugin.cs
//  说明：Modbus-TCP PLC 插件描述符。声明连接参数元数据（IP/端口/站号/超时），
//        运行时工厂按配置创建 PLC 客户端实例（支持多 PLC 实例）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Modbus.Models;
using AppFramework.Hardware.PLC.Plugins;

namespace AppFramework.Hardware.PLC.Modbus.Plugins;

/// <summary>
/// Modbus-TCP PLC 插件描述符（静态单例，App 层插件数组挂接用）。
/// </summary>
public sealed class ModbusTcpPlcPlugin : IPlcPluginDescriptor
{
    /// <summary>插件单例（App 层插件数组挂接用）</summary>
    public static ModbusTcpPlcPlugin Instance { get; } = new();

    private ModbusTcpPlcPlugin()
    {
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.ModbusTcp;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginModbusTcp";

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
            DefaultValue = "502",
            Min = 1,
            Max = 65535
        },
        new ConnectionPropertyDescriptor
        {
            Key = "Station",
            DisplayNameKey = "HSW_PlcStation",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "1",
            Min = 0,
            Max = 255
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

        var options = new ModbusTcpPlcOptions
        {
            Name = config.Name,
            IpAddress = GetString(config, "IpAddress"),
            Port = GetInt(config, "Port"),
            Station = (byte)GetInt(config, "Station"),
            ConnectTimeoutMs = GetInt(config, "ConnectTimeoutMs"),
            ReceiveTimeoutMs = GetInt(config, "ReceiveTimeoutMs")
        };

        var client = new ModbusTcpPlcClient(options);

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
