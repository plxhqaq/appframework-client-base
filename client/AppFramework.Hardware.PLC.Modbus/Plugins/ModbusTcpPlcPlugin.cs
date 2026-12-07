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
using HslCommunication.Core;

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
        },
        new ConnectionPropertyDescriptor
        {
            Key = "HeartbeatAddress",
            DisplayNameKey = "HSW_HeartbeatAddress",
            DefaultValue = "100"
        },
        new ConnectionPropertyDescriptor
        {
            Key = "StringLength",
            DisplayNameKey = "HSW_PlcStringLength",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "32",
            Min = 1,
            Max = 255
        },
        new ConnectionPropertyDescriptor
        {
            Key = "DataFormat",
            DisplayNameKey = "HSW_PlcDataFormat",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(HslCommunication.Core.DataFormat.CDAB),
            ChoicesProvider = static () => DataFormatChoices
        },
        new ConnectionPropertyDescriptor
        {
            Key = "IsStringReverse",
            DisplayNameKey = "HSW_PlcStringReverse",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "true",
            ChoicesProvider = static () => BoolChoices
        }
    ];

    private static IReadOnlyList<ChoiceOption> DataFormatChoices { get; } =
    [
        new(nameof(HslCommunication.Core.DataFormat.ABCD), "ABCD"),
        new(nameof(HslCommunication.Core.DataFormat.BADC), "BADC"),
        new(nameof(HslCommunication.Core.DataFormat.CDAB), "CDAB"),
        new(nameof(HslCommunication.Core.DataFormat.DCBA), "DCBA")
    ];

    private static IReadOnlyList<ChoiceOption> BoolChoices { get; } =
    [
        new("true", "true"),
        new("false", "false")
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
            ReceiveTimeoutMs = GetInt(config, "ReceiveTimeoutMs"),
            HeartbeatAddress = GetString(config, "HeartbeatAddress"),
            StringLength = (ushort)Math.Clamp(GetInt(config, "StringLength"), 1, 255),
            DataFormat = GetDataFormat(config),
            IsStringReverse = GetBool(config, "IsStringReverse")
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

    /// <summary>按描述符读取布尔参数（缺失/非法回退默认值）</summary>
    private bool GetBool(PlcConnectionConfig config, string key)
    {
        ConnectionPropertyDescriptor descriptor = ConnectionProperties.First(p => p.Key == key);
        return config.Settings.TryGetValue(key, out string? value) && bool.TryParse(value, out bool parsed)
            ? parsed
            : bool.Parse(descriptor.DefaultValue);
    }

    /// <summary>按描述符读取 32 位字序（缺失/非法回退默认值）</summary>
    private HslCommunication.Core.DataFormat GetDataFormat(PlcConnectionConfig config)
    {
        ConnectionPropertyDescriptor descriptor = ConnectionProperties.First(p => p.Key == "DataFormat");
        return config.Settings.TryGetValue("DataFormat", out string? value)
            && Enum.TryParse(value, ignoreCase: true, out HslCommunication.Core.DataFormat parsed)
            ? parsed
            : Enum.Parse<HslCommunication.Core.DataFormat>(descriptor.DefaultValue);
    }
}
