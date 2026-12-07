// ============================================================================
//  文件：ModbusRtuPlcPlugin.cs
//  说明：Modbus-RTU（RS485 串口）PLC 插件描述符。声明串口连接参数元数据
//        （端口/波特率/数据位/校验位/停止位/站号/超时/RTS/静默延时/心跳地址），
//        运行时工厂按配置创建 PLC 客户端实例（支持多 PLC 实例）。
//        默认值与伺服压机老程序一致：115200 / 8 / 偶校验 / 1 停止位、站号 1。
// ============================================================================

using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Modbus.Models;
using AppFramework.Hardware.PLC.Plugins;
using HslCommunication.Core;

namespace AppFramework.Hardware.PLC.Modbus.Plugins;

/// <summary>
/// Modbus-RTU PLC 插件描述符（静态单例，App 层插件数组挂接用）。
/// </summary>
public sealed class ModbusRtuPlcPlugin : IPlcPluginDescriptor
{
    /// <summary>波特率选项（RS485 常用档位；伺服压机现场固定 115200）</summary>
    private static readonly ChoiceOption[] BaudRateChoices =
    [
        new("9600", "9600"),
        new("19200", "19200"),
        new("38400", "38400"),
        new("57600", "57600"),
        new("115200", "115200")
    ];

    /// <summary>数据位选项（7/8）</summary>
    private static readonly ChoiceOption[] DataBitsChoices =
    [
        new("7", "7"),
        new("8", "8")
    ];

    /// <summary>校验位选项（值=Parity 名；展示同值，技术术语；伺服压机现场偶数校验）</summary>
    private static readonly ChoiceOption[] ParityChoices =
    [
        new(nameof(Parity.None), nameof(Parity.None)),
        new(nameof(Parity.Odd), nameof(Parity.Odd)),
        new(nameof(Parity.Even), nameof(Parity.Even)),
        new(nameof(Parity.Mark), nameof(Parity.Mark)),
        new(nameof(Parity.Space), nameof(Parity.Space))
    ];

    /// <summary>停止位选项（值=StopBits 名；展示用通用写法 1/1.5/2）</summary>
    private static readonly ChoiceOption[] StopBitsChoices =
    [
        new(nameof(StopBits.One), "1"),
        new(nameof(StopBits.OnePointFive), "1.5"),
        new(nameof(StopBits.Two), "2")
    ];

    /// <summary>布尔选项（ON/OFF 展示）</summary>
    private static readonly ChoiceOption[] BoolChoices =
    [
        new("true", "ON"),
        new("false", "OFF")
    ];

    /// <summary>串口名选项（运行时枚举本机串口，按名排序；无串口时为空列表，编辑器兜底显示当前配置值）</summary>
    private static IReadOnlyList<ChoiceOption> SerialPortChoices() =>
        SerialPort.GetPortNames()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .Select(static name => new ChoiceOption(name, name))
            .ToArray();

    /// <summary>
    /// 插件单例（App 层插件清单挂接用）。必须保持在所有被实例初始化器按值引用的
    /// 静态字段之后——类型初始化按声明顺序执行，提前声明会让描述符捕获到 null。
    /// </summary>
    public static ModbusRtuPlcPlugin Instance { get; } = new();

    private ModbusRtuPlcPlugin()
    {
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.ModbusRtu;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginModbusRtu";

    /// <inheritdoc />
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new ConnectionPropertyDescriptor
        {
            Key = "PortName",
            DisplayNameKey = "HSW_SerialPort",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "COM1",
            ChoicesProvider = static () => SerialPortChoices()
        },
        new ConnectionPropertyDescriptor
        {
            Key = "BaudRate",
            DisplayNameKey = "HSW_BaudRate",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "115200",
            ChoicesProvider = static () => BaudRateChoices
        },
        new ConnectionPropertyDescriptor
        {
            Key = "DataBits",
            DisplayNameKey = "HSW_DataBits",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "8",
            ChoicesProvider = static () => DataBitsChoices
        },
        new ConnectionPropertyDescriptor
        {
            Key = "Parity",
            DisplayNameKey = "HSW_Parity",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(Parity.Even),
            ChoicesProvider = static () => ParityChoices
        },
        new ConnectionPropertyDescriptor
        {
            Key = "StopBits",
            DisplayNameKey = "HSW_StopBits",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(StopBits.One),
            ChoicesProvider = static () => StopBitsChoices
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
            DefaultValue = "5000",
            Min = 100,
            Max = 60000
        },
        new ConnectionPropertyDescriptor
        {
            Key = "RtsEnable",
            DisplayNameKey = "HSW_RtsEnable",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "false",
            ChoicesProvider = static () => BoolChoices
        },
        new ConnectionPropertyDescriptor
        {
            Key = "SleepTimeMs",
            DisplayNameKey = "HSW_SleepTime",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "20",
            Min = 0,
            Max = 500
        },
        new ConnectionPropertyDescriptor
        {
            Key = "HeartbeatAddress",
            DisplayNameKey = "HSW_HeartbeatAddress",
            DefaultValue = "5376"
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
            DefaultValue = nameof(DataFormat.CDAB),
            ChoicesProvider = static () => DataFormatChoices
        },
        new ConnectionPropertyDescriptor
        {
            Key = "IsStringReverse",
            DisplayNameKey = "HSW_PlcStringReverse",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "false",
            ChoicesProvider = static () => BoolChoices
        }
    ];

    private static IReadOnlyList<ChoiceOption> DataFormatChoices { get; } =
    [
        new(nameof(DataFormat.ABCD), "ABCD"),
        new(nameof(DataFormat.BADC), "BADC"),
        new(nameof(DataFormat.CDAB), "CDAB"),
        new(nameof(DataFormat.DCBA), "DCBA")
    ];

    /// <inheritdoc />
    public IPlcClient CreatePlc(IServiceProvider services, PlcConnectionConfig config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        var options = new ModbusRtuPlcOptions
        {
            Name = config.Name,
            PortName = GetString(config, "PortName"),
            BaudRate = GetInt(config, "BaudRate"),
            DataBits = GetInt(config, "DataBits"),
            Parity = ModbusRtuPlcOptions.ParseParity(GetString(config, "Parity")),
            StopBits = ModbusRtuPlcOptions.ParseStopBits(GetString(config, "StopBits")),
            Station = (byte)GetInt(config, "Station"),
            ConnectTimeoutMs = GetInt(config, "ConnectTimeoutMs"),
            ReceiveTimeoutMs = GetInt(config, "ReceiveTimeoutMs"),
            RtsEnable = GetBool(config, "RtsEnable"),
            SleepTimeMs = GetInt(config, "SleepTimeMs"),
            HeartbeatAddress = GetString(config, "HeartbeatAddress"),
            StringLength = (ushort)Math.Clamp(GetInt(config, "StringLength"), 1, 255),
            DataFormat = GetDataFormat(config),
            IsStringReverse = GetBool(config, "IsStringReverse")
        };

        var client = new ModbusRtuPlcClient(options);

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
    private DataFormat GetDataFormat(PlcConnectionConfig config)
    {
        ConnectionPropertyDescriptor descriptor = ConnectionProperties.First(p => p.Key == "DataFormat");
        return config.Settings.TryGetValue("DataFormat", out string? value)
            && Enum.TryParse(value, ignoreCase: true, out DataFormat parsed)
            ? parsed
            : Enum.Parse<DataFormat>(descriptor.DefaultValue);
    }
}
