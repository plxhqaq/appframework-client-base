using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.UC2836B;

/// <summary>优策 UC2836B 插件描述符。</summary>
public sealed class Uc2836BPlugin : IInstrumentPluginDescriptor
{
    private static readonly ChoiceOption[] BaudRates =
    [
        new("9600", "9600"), new("19200", "19200"), new("38400", "38400"),
        new("57600", "57600"), new("115200", "115200")
    ];

    private static readonly ChoiceOption[] DataBitsChoices = [new("5", "5"), new("6", "6"), new("7", "7"), new("8", "8")];

    private static readonly ChoiceOption[] StopBitsChoices =
    [
        new(nameof(StopBits.One), "1"), new(nameof(StopBits.OnePointFive), "1.5"), new(nameof(StopBits.Two), "2")
    ];

    private static readonly ChoiceOption[] ParityChoices =
    [
        new(nameof(Parity.None), "None") { DisplayKey = "HSW_Opt_ParityNone" },
        new(nameof(Parity.Odd), "Odd") { DisplayKey = "HSW_Opt_ParityOdd" },
        new(nameof(Parity.Even), "Even") { DisplayKey = "HSW_Opt_ParityEven" },
        new(nameof(Parity.Mark), "Mark") { DisplayKey = "HSW_Opt_ParityMark" },
        new(nameof(Parity.Space), "Space") { DisplayKey = "HSW_Opt_ParitySpace" }
    ];

    private static readonly ChoiceOption[] HandshakeChoices =
    [
        new(nameof(Handshake.None), "None") { DisplayKey = "HSW_Opt_FlowNone" },
        new(nameof(Handshake.XOnXOff), "XON/XOFF") { DisplayKey = "HSW_Opt_FlowXonXoff" },
        new(nameof(Handshake.RequestToSend), "RTS/CTS") { DisplayKey = "HSW_Opt_FlowRtsCts" },
        new(nameof(Handshake.RequestToSendXOnXOff), "RTS/CTS + XON/XOFF") { DisplayKey = "HSW_Opt_FlowRtsCtsXonXoff" }
    ];

    private const InstrumentCommandDelimiter DefaultDelimiter = InstrumentCommandDelimiter.CrLf;

    private Uc2836BPlugin() { }

    public string TypeId => HardwareDeviceTypes.UC2836B;
    public string DisplayNameKey => "HSW_PluginUC2836B";

    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new() { Key = "PortName", DisplayNameKey = "HSW_UC2836BPortName", Kind = PropertyEditorKind.Choice, DefaultValue = "COM1", ChoicesProvider = SerialPortChoices },
        new() { Key = "BaudRate", DisplayNameKey = "HSW_UC2836BBaudRate", Kind = PropertyEditorKind.Choice, DefaultValue = "9600", ChoicesProvider = static () => BaudRates },
        new() { Key = "DataBits", DisplayNameKey = "HSW_UC2836BDataBits", Kind = PropertyEditorKind.Choice, DefaultValue = "8", ChoicesProvider = static () => DataBitsChoices },
        new() { Key = "StopBits", DisplayNameKey = "HSW_UC2836BStopBits", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(StopBits.One), ChoicesProvider = static () => StopBitsChoices },
        new() { Key = "Parity", DisplayNameKey = "HSW_UC2836BParity", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(Parity.None), ChoicesProvider = static () => ParityChoices },
        new() { Key = "FlowControl", DisplayNameKey = "HSW_UC2836BFlowControl", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(Handshake.None), ChoicesProvider = static () => HandshakeChoices },
        new() { Key = "CommandTimeoutMs", DisplayNameKey = "HSW_UC2836BCommandTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "2000", Min = 100, Max = 120000 },
        new() { Key = "ResponseTimeoutMs", DisplayNameKey = "HSW_UC2836BResponseTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "3000", Min = 100, Max = 120000 },
        new() { Key = "HandshakeTimeoutMs", DisplayNameKey = "HSW_UC2836BHandshakeTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "5000", Min = 100, Max = 120000 },
        ..InstrumentCommandPropertyFactory.CreateProperties(DefaultDelimiter)
    ];

    public static Uc2836BPlugin Instance { get; } = new();

    public IInstrumentDevice CreateInstrument(IServiceProvider services, InstrumentInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Uc2836BConnectionOptions options = new()
        {
            PortName = InstrumentConfigReader.GetString(ConnectionProperties, config, "PortName"),
            BaudRate = InstrumentConfigReader.GetInt(ConnectionProperties, config, "BaudRate"),
            DataBits = InstrumentConfigReader.GetInt(ConnectionProperties, config, "DataBits"),
            StopBits = Uc2836BConnectionOptions.ParseStopBits(InstrumentConfigReader.GetString(ConnectionProperties, config, "StopBits")),
            Parity = Uc2836BConnectionOptions.ParseParity(InstrumentConfigReader.GetString(ConnectionProperties, config, "Parity")),
            Handshake = Uc2836BConnectionOptions.ParseHandshake(InstrumentConfigReader.GetString(ConnectionProperties, config, "FlowControl")),
            CommandTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "CommandTimeoutMs"),
            ResponseTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "ResponseTimeoutMs"),
            HandshakeTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "HandshakeTimeoutMs"),
            CommandFormat = InstrumentCommandPropertyFactory.Read(ConnectionProperties, config, DefaultDelimiter)
        };
        Uc2836BDevice device = new(config.Name, options)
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
