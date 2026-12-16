using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH2518A30;

/// <summary>TH2518A-30 仪器插件：串口/LAN 双模式 + 统一指令格式设置。</summary>
public sealed class Th2518A30Plugin : IInstrumentPluginDescriptor
{
    private static readonly ChoiceOption[] ModeChoices =
    [
        new(nameof(Th2518A30ConnectionMode.Com), "COM") { DisplayKey = "HSW_Opt_ConnectionCom" },
        new(nameof(Th2518A30ConnectionMode.Lan), "LAN") { DisplayKey = "HSW_Opt_ConnectionLan" }
    ];

    private static readonly ChoiceOption[] BaudRateChoices =
    [
        new("9600", "9600"), new("19200", "19200"), new("38400", "38400"),
        new("57600", "57600"), new("115200", "115200")
    ];

    private static readonly ChoiceOption[] DataBitsChoices =
    [
        new("5", "5"), new("6", "6"), new("7", "7"), new("8", "8")
    ];

    private static readonly ChoiceOption[] StopBitsChoices =
    [
        new(nameof(StopBits.One), "1"),
        new(nameof(StopBits.OnePointFive), "1.5"),
        new(nameof(StopBits.Two), "2")
    ];

    private static readonly ChoiceOption[] ParityChoices =
    [
        new(nameof(Parity.None), "None") { DisplayKey = "HSW_Opt_ParityNone" },
        new(nameof(Parity.Odd), "Odd") { DisplayKey = "HSW_Opt_ParityOdd" },
        new(nameof(Parity.Even), "Even") { DisplayKey = "HSW_Opt_ParityEven" },
        new(nameof(Parity.Mark), "Mark") { DisplayKey = "HSW_Opt_ParityMark" },
        new(nameof(Parity.Space), "Space") { DisplayKey = "HSW_Opt_ParitySpace" }
    ];

    private static readonly HashSet<string> ModeCom = new(StringComparer.OrdinalIgnoreCase) { nameof(Th2518A30ConnectionMode.Com) };
    private static readonly HashSet<string> ModeLan = new(StringComparer.OrdinalIgnoreCase) { nameof(Th2518A30ConnectionMode.Lan) };
    private const InstrumentCommandDelimiter DefaultDelimiter = InstrumentCommandDelimiter.Lf;

    public static Th2518A30Plugin Instance { get; } = new();
    private Th2518A30Plugin() { }

    public string TypeId => HardwareDeviceTypes.TH2518A30;

    public string DisplayNameKey => "HSW_PluginTh2518A30";

    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new()
        {
            Key = "Mode",
            DisplayNameKey = "HSW_Th2518Mode",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(Th2518A30ConnectionMode.Lan),
            ChoicesProvider = static () => ModeChoices
        },
        new()
        {
            Key = "PortName",
            DisplayNameKey = "HSW_Th2518PortName",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "COM1",
            ChoicesProvider = SerialPortChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ModeCom
        },
        new()
        {
            Key = "BaudRate",
            DisplayNameKey = "HSW_Th2518BaudRate",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "9600",
            ChoicesProvider = static () => BaudRateChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ModeCom
        },
        new()
        {
            Key = "DataBits",
            DisplayNameKey = "HSW_Th2518DataBits",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "8",
            ChoicesProvider = static () => DataBitsChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ModeCom
        },
        new()
        {
            Key = "StopBits",
            DisplayNameKey = "HSW_Th2518StopBits",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(StopBits.One),
            ChoicesProvider = static () => StopBitsChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ModeCom
        },
        new()
        {
            Key = "Parity",
            DisplayNameKey = "HSW_Th2518Parity",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(Parity.None),
            ChoicesProvider = static () => ParityChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ModeCom
        },
        new()
        {
            Key = "IpAddress",
            DisplayNameKey = "HSW_Th2518Ip",
            DefaultValue = "192.168.1.210",
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ModeLan
        },
        new()
        {
            Key = "TcpPort",
            DisplayNameKey = "HSW_Th2518TcpPort",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "8000",
            Min = 1,
            Max = 65535,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ModeLan
        },
        new() { Key = "ConnectTimeoutMs", DisplayNameKey = "HSW_ConnectTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "3000", Min = 100, Max = 60000 },
        new() { Key = "ResponseTimeoutMs", DisplayNameKey = "HSW_ReceiveTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "30000", Min = 100, Max = 120000 },
        ..InstrumentCommandPropertyFactory.CreateProperties(DefaultDelimiter)
    ];

    public IInstrumentDevice CreateInstrument(IServiceProvider services, InstrumentInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        Th2518A30ConnectionOptions options = new()
        {
            Mode = Th2518A30ConnectionOptions.ParseMode(InstrumentConfigReader.GetString(ConnectionProperties, config, "Mode")),
            PortName = InstrumentConfigReader.GetString(ConnectionProperties, config, "PortName"),
            BaudRate = InstrumentConfigReader.GetInt(ConnectionProperties, config, "BaudRate"),
            DataBits = InstrumentConfigReader.GetInt(ConnectionProperties, config, "DataBits"),
            StopBits = Th2518A30ConnectionOptions.ParseStopBits(InstrumentConfigReader.GetString(ConnectionProperties, config, "StopBits")),
            Parity = Th2518A30ConnectionOptions.ParseParity(InstrumentConfigReader.GetString(ConnectionProperties, config, "Parity")),
            IpAddress = InstrumentConfigReader.GetString(ConnectionProperties, config, "IpAddress"),
            TcpPort = InstrumentConfigReader.GetInt(ConnectionProperties, config, "TcpPort"),
            ConnectTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "ConnectTimeoutMs"),
            ResponseTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "ResponseTimeoutMs"),
            CommandFormat = InstrumentCommandPropertyFactory.Read(ConnectionProperties, config, DefaultDelimiter)
        };
        Th2518A30Device device = new(config.Name, options);
        device.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));
        return device;
    }

    private static IReadOnlyList<ChoiceOption> SerialPortChoices() => SerialPort.GetPortNames()
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
        .Select(static name => new ChoiceOption(name, name))
        .ToArray();
}
