using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2690;

/// <summary>TH2690 插件描述符。仅暴露连接、身份识别、只读诊断与受控安全停止所需配置。</summary>
public sealed class Th2690Plugin : IInstrumentPluginDescriptor
{
    private static readonly ChoiceOption[] Modes =
    [
        new("Com", "COM") { DisplayKey = "HSW_Opt_ConnectionCom" },
        new("Lan", "LAN") { DisplayKey = "HSW_Opt_ConnectionLan" }
    ];

    private const InstrumentCommandDelimiter DefaultDelimiter = InstrumentCommandDelimiter.Lf;

    private static readonly ChoiceOption[] BaudRates =
    [
        new("9600", "9600"),
        new("38400", "38400"),
        new("57600", "57600"),
        new("115200", "115200")
    ];

    private Th2690Plugin()
    {
    }

    public string TypeId => HardwareDeviceTypes.TH2690;

    public string DisplayNameKey => "HSW_PluginTH2690";

    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new()
        {
            Key = "Mode",
            DisplayNameKey = "HSW_Th2690Mode",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "Com",
            ChoicesProvider = static () => Modes
        },
        new()
        {
            Key = "PortName",
            DisplayNameKey = "HSW_Th2690PortName",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "COM1",
            ChoicesProvider = SerialPortChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Com" }
        },
        new()
        {
            Key = "BaudRate",
            DisplayNameKey = "HSW_Th2690BaudRate",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "9600",
            ChoicesProvider = static () => BaudRates,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Com" }
        },
        new()
        {
            Key = "Host",
            DisplayNameKey = "HSW_Th2690LanIp",
            Kind = PropertyEditorKind.Text,
            DefaultValue = string.Empty,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Lan" }
        },
        new()
        {
            Key = "Port",
            DisplayNameKey = "HSW_Th2690LanPort",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "0",
            Min = 1,
            Max = 65535,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Lan" }
        },
        new()
        {
            Key = "CommandTimeoutMs",
            DisplayNameKey = "HSW_Th2690CommandTimeout",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "2000",
            Min = 100,
            Max = 120000
        },
        new()
        {
            Key = "ResponseTimeoutMs",
            DisplayNameKey = "HSW_Th2690ResponseTimeout",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "5000",
            Min = 100,
            Max = 120000
        },
        new()
        {
            Key = "HandshakeTimeoutMs",
            DisplayNameKey = "HSW_Th2690HandshakeTimeout",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "5000",
            Min = 100,
            Max = 120000
        },
        ..InstrumentCommandPropertyFactory.CreateProperties(DefaultDelimiter)
    ];

    public static Th2690Plugin Instance { get; } = new();

    public IInstrumentDevice CreateInstrument(IServiceProvider services, InstrumentInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Th2690ConnectionOptions options = new()
        {
            Mode = Th2690ConnectionOptions.ParseMode(
                InstrumentConfigReader.GetString(ConnectionProperties, config, "Mode")),
            PortName = InstrumentConfigReader.GetString(ConnectionProperties, config, "PortName"),
            BaudRate = InstrumentConfigReader.GetInt(ConnectionProperties, config, "BaudRate"),
            Host = InstrumentConfigReader.GetString(ConnectionProperties, config, "Host"),
            Port = InstrumentConfigReader.GetInt(ConnectionProperties, config, "Port"),
            CommandTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "CommandTimeoutMs"),
            ResponseTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "ResponseTimeoutMs"),
            HandshakeTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "HandshakeTimeoutMs"),
            CommandFormat = InstrumentCommandPropertyFactory.Read(ConnectionProperties, config, DefaultDelimiter)
        };

        Th2690Device device = new(config.Name, options)
        {
            AutoStart = config.AutoStart,
            AutoReconnect = config.AutoReconnect,
            ReconnectIntervalSeconds = config.ReconnectIntervalSeconds
        };
        device.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));
        return device;
    }

    private static IReadOnlyList<ChoiceOption> SerialPortChoices() => SerialPort.GetPortNames()
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
        .Select(static name => new ChoiceOption(name, name))
        .ToArray();
}
