using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.LcrSerial;

/// <summary>LCR 插件描述符。</summary>
public sealed class LcrSerialPlugin : IInstrumentPluginDescriptor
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

    private LcrSerialPlugin() { }

    public string TypeId => HardwareDeviceTypes.LcrSerial;
    public string DisplayNameKey => "HSW_PluginLcrSerial";

    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new() { Key = "PortName", DisplayNameKey = "HSW_LcrPortName", Kind = PropertyEditorKind.Choice, DefaultValue = "COM1", ChoicesProvider = SerialPortChoices },
        new() { Key = "BaudRate", DisplayNameKey = "HSW_LcrBaudRate", Kind = PropertyEditorKind.Choice, DefaultValue = "9600", ChoicesProvider = static () => BaudRates },
        new() { Key = "DataBits", DisplayNameKey = "HSW_LcrDataBits", Kind = PropertyEditorKind.Choice, DefaultValue = "8", ChoicesProvider = static () => DataBitsChoices },
        new() { Key = "StopBits", DisplayNameKey = "HSW_LcrStopBits", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(StopBits.One), ChoicesProvider = static () => StopBitsChoices },
        new() { Key = "Parity", DisplayNameKey = "HSW_LcrParity", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(Parity.None), ChoicesProvider = static () => ParityChoices },
        new() { Key = "FlowControl", DisplayNameKey = "HSW_LcrFlowControl", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(Handshake.None), ChoicesProvider = static () => HandshakeChoices },
        new() { Key = "CommandTimeoutMs", DisplayNameKey = "HSW_LcrCommandTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "2000", Min = 100, Max = 120000 },
        new() { Key = "ResponseTimeoutMs", DisplayNameKey = "HSW_LcrResponseTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "3000", Min = 100, Max = 120000 },
        new() { Key = "HandshakeTimeoutMs", DisplayNameKey = "HSW_LcrHandshakeTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "5000", Min = 100, Max = 120000 },
        ..InstrumentCommandPropertyFactory.CreateProperties(DefaultDelimiter)
    ];

    public static LcrSerialPlugin Instance { get; } = new();

    public IInstrumentDevice CreateInstrument(IServiceProvider services, InstrumentInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        LcrSerialConnectionOptions options = new()
        {
            PortName = InstrumentConfigReader.GetString(ConnectionProperties, config, "PortName"),
            BaudRate = InstrumentConfigReader.GetInt(ConnectionProperties, config, "BaudRate"),
            DataBits = InstrumentConfigReader.GetInt(ConnectionProperties, config, "DataBits"),
            StopBits = LcrSerialConnectionOptions.ParseStopBits(InstrumentConfigReader.GetString(ConnectionProperties, config, "StopBits")),
            Parity = LcrSerialConnectionOptions.ParseParity(InstrumentConfigReader.GetString(ConnectionProperties, config, "Parity")),
            Handshake = LcrSerialConnectionOptions.ParseHandshake(InstrumentConfigReader.GetString(ConnectionProperties, config, "FlowControl")),
            CommandTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "CommandTimeoutMs"),
            ResponseTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "ResponseTimeoutMs"),
            HandshakeTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "HandshakeTimeoutMs"),
            CommandFormat = InstrumentCommandPropertyFactory.Read(ConnectionProperties, config, DefaultDelimiter)
        };
        LcrSerialDevice device = new(config.Name, options)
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
