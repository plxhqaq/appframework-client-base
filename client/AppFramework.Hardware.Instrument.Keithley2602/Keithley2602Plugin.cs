using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.Keithley2602;

/// <summary>Keithley 2602 串口 TSP 插件描述符。</summary>
public sealed class Keithley2602Plugin : IInstrumentPluginDescriptor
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
        new(nameof(Parity.None), "None"), new(nameof(Parity.Odd), "Odd"), new(nameof(Parity.Even), "Even"),
        new(nameof(Parity.Mark), "Mark"), new(nameof(Parity.Space), "Space")
    ];

    private static readonly ChoiceOption[] HandshakeChoices =
    [
        new(nameof(Handshake.None), "None"), new(nameof(Handshake.XOnXOff), "XON/XOFF"),
        new(nameof(Handshake.RequestToSend), "RTS/CTS"),
        new(nameof(Handshake.RequestToSendXOnXOff), "RTS/CTS + XON/XOFF")
    ];

    private Keithley2602Plugin() { }

    public string TypeId => HardwareDeviceTypes.Keithley2602;
    public string DisplayNameKey => "HSW_PluginKeithley2602";

    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new() { Key = "PortName", DisplayNameKey = "HSW_KeithleyPortName", Kind = PropertyEditorKind.Choice, DefaultValue = "COM1", ChoicesProvider = SerialPortChoices },
        new() { Key = "BaudRate", DisplayNameKey = "HSW_KeithleyBaudRate", Kind = PropertyEditorKind.Choice, DefaultValue = "9600", ChoicesProvider = static () => BaudRates },
        new() { Key = "DataBits", DisplayNameKey = "HSW_KeithleyDataBits", Kind = PropertyEditorKind.Choice, DefaultValue = "8", ChoicesProvider = static () => DataBitsChoices },
        new() { Key = "StopBits", DisplayNameKey = "HSW_KeithleyStopBits", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(StopBits.One), ChoicesProvider = static () => StopBitsChoices },
        new() { Key = "Parity", DisplayNameKey = "HSW_KeithleyParity", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(Parity.None), ChoicesProvider = static () => ParityChoices },
        new() { Key = "FlowControl", DisplayNameKey = "HSW_KeithleyFlowControl", Kind = PropertyEditorKind.Choice, DefaultValue = nameof(Handshake.None), ChoicesProvider = static () => HandshakeChoices },
        new() { Key = "CommandTimeoutMs", DisplayNameKey = "HSW_KeithleyCommandTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "2000", Min = 100, Max = 120000 },
        new() { Key = "ResponseTimeoutMs", DisplayNameKey = "HSW_KeithleyResponseTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "5000", Min = 100, Max = 120000 },
        new() { Key = "HandshakeTimeoutMs", DisplayNameKey = "HSW_KeithleyHandshakeTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "5000", Min = 100, Max = 120000 }
    ];

    public static Keithley2602Plugin Instance { get; } = new();

    public IInstrumentDevice CreateInstrument(IServiceProvider services, InstrumentInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        Keithley2602ConnectionOptions options = new()
        {
            PortName = InstrumentConfigReader.GetString(ConnectionProperties, config, "PortName"),
            BaudRate = InstrumentConfigReader.GetInt(ConnectionProperties, config, "BaudRate"),
            DataBits = InstrumentConfigReader.GetInt(ConnectionProperties, config, "DataBits"),
            StopBits = Keithley2602ConnectionOptions.ParseStopBits(InstrumentConfigReader.GetString(ConnectionProperties, config, "StopBits")),
            Parity = Keithley2602ConnectionOptions.ParseParity(InstrumentConfigReader.GetString(ConnectionProperties, config, "Parity")),
            Handshake = Keithley2602ConnectionOptions.ParseHandshake(InstrumentConfigReader.GetString(ConnectionProperties, config, "FlowControl")),
            CommandTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "CommandTimeoutMs"),
            ResponseTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "ResponseTimeoutMs"),
            HandshakeTimeoutMs = InstrumentConfigReader.GetInt(ConnectionProperties, config, "HandshakeTimeoutMs")
        };
        Keithley2602Device device = new(config.Name, options)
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
