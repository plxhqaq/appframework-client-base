// ============================================================================
//  文件：Th9110Plugin.cs
//  说明：TH9110 绝缘耐压测试仪插件描述符。声明连接参数元数据（传输模式/
//        串口/波特率/数据位/停止位/校验位/流控/IP/端口/自动置总线开关），
//        运行时工厂按配置创建 Th9110Device。Settings 键与现场配置（硬件设置页
//        动态表单）一一对应；串口组与网口组按传输模式条件显隐
//        （VisibleWhen Mode=Com / Mode=Tcp）。
// ============================================================================

using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;

namespace AppFramework.Hardware.Instrument.TH9110;
/// <summary>
/// TH9110 仪器插件描述符（静态单例，App 层插件清单挂接用）。
/// 静态初始化顺序约束：ConnectionProperties 以「值拷贝」捕获 ComOnlyModes/TcpOnlyModes，
/// 故单例 Instance 必须声明在这两个字段之后（类型初始化器按声明顺序执行，
/// 顺序颠倒时描述符拿到 null，设置页条件显隐静默退化为全部恒可见）；
/// 新增同型静态字段时被实例初始化器按值引用的，一律放在 Instance 之前。
/// </summary>
public sealed class Th9110Plugin : IInstrumentPluginDescriptor
{
    /// <summary>TH9110 默认结束符 LF（指令集默认 SCPI）</summary>
    private static readonly InstrumentCommandDelimiter DefaultDelimiter = InstrumentCommandDelimiter.Lf;

    private Th9110Plugin()
    {
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.TH9110;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginTh9110";

    /// <inheritdoc />
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new ConnectionPropertyDescriptor
        {
            Key = "Mode",
            DisplayNameKey = "HSW_Th9110Mode",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(Th9110TransportMode.Com),
            ChoicesProvider = static () => ModeChoices
        },
        new ConnectionPropertyDescriptor
        {
            Key = "PortName",
            DisplayNameKey = "HSW_Th9110ComPort",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "COM1",
            ChoicesProvider = static () => SerialPortChoices(),
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ComOnlyModes
        },
        new ConnectionPropertyDescriptor
        {
            Key = "BaudRate",
            DisplayNameKey = "HSW_Th9110BaudRate",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "9600",
            ChoicesProvider = static () => BaudRateChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ComOnlyModes
        },
        new ConnectionPropertyDescriptor
        {
            Key = "DataBits",
            DisplayNameKey = "HSW_Th9110DataBits",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "8",
            ChoicesProvider = static () => DataBitsChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ComOnlyModes
        },
        new ConnectionPropertyDescriptor
        {
            Key = "StopBits",
            DisplayNameKey = "HSW_Th9110StopBits",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(StopBits.One),
            ChoicesProvider = static () => StopBitsChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ComOnlyModes
        },
        new ConnectionPropertyDescriptor
        {
            Key = "Parity",
            DisplayNameKey = "HSW_Th9110Parity",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(Parity.None),
            ChoicesProvider = static () => ParityChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ComOnlyModes
        },
        new ConnectionPropertyDescriptor
        {
            Key = "FlowControl",
            DisplayNameKey = "HSW_Th9110FlowControl",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = nameof(Handshake.None),
            ChoicesProvider = static () => FlowControlChoices,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = ComOnlyModes
        },
        new ConnectionPropertyDescriptor
        {
            Key = "IpAddress",
            DisplayNameKey = "HSW_Th9110Ip",
            DefaultValue = "192.168.1.200",
            VisibleWhenKey = "Mode",
            VisibleWhenValues = TcpOnlyModes
        },
        new ConnectionPropertyDescriptor
        {
            Key = "TcpPort",
            DisplayNameKey = "HSW_Th9110TcpPort",
            Kind = PropertyEditorKind.Integer,
            DefaultValue = "23",
            Min = 1,
            Max = 65535,
            VisibleWhenKey = "Mode",
            VisibleWhenValues = TcpOnlyModes
        },
        new ConnectionPropertyDescriptor
        {
            Key = "AutoSetBusTrigger",
            DisplayNameKey = "HSW_Th9110AutoBus",
            Kind = PropertyEditorKind.Choice,
            DefaultValue = "true",
            ChoicesProvider = static () => BoolChoices
        },
        ..InstrumentCommandPropertyFactory.CreateProperties(DefaultDelimiter)
    ];

    /// <summary>传输模式选项（值=落库文本；展示经资源键本地化，缺键回退裸值。Com=本机串口，Tcp=串口转网口）</summary>
    private static readonly ChoiceOption[] ModeChoices =
    [
        new(nameof(Th9110TransportMode.Com), nameof(Th9110TransportMode.Com)) { DisplayKey = "HSW_Th9110ModeCom" },
        new(nameof(Th9110TransportMode.Tcp), nameof(Th9110TransportMode.Tcp)) { DisplayKey = "HSW_Th9110ModeTcp" }
    ];

    /// <summary>串口参数组的条件可见性（传输模式 = Com 时显示）</summary>
    private static readonly IReadOnlySet<string> ComOnlyModes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { nameof(Th9110TransportMode.Com) };

    /// <summary>网口参数组的条件可见性（传输模式 = Tcp 时显示）</summary>
    private static readonly IReadOnlySet<string> TcpOnlyModes =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { nameof(Th9110TransportMode.Tcp) };

    /// <summary>波特率选项（仪表支持 9600/19200/38400/115200）</summary>
    private static readonly ChoiceOption[] BaudRateChoices =
    [
        new("9600", "9600"),
        new("19200", "19200"),
        new("38400", "38400"),
        new("115200", "115200")
    ];

    /// <summary>数据位选项（串口标准 5-8；仪表侧须一致）</summary>
    private static readonly ChoiceOption[] DataBitsChoices =
    [
        new("5", "5"),
        new("6", "6"),
        new("7", "7"),
        new("8", "8")
    ];

    /// <summary>停止位选项（值=StopBits 名；展示用通用写法 1/1.5/2）</summary>
    private static readonly ChoiceOption[] StopBitsChoices =
    [
        new(nameof(StopBits.One), "1"),
        new(nameof(StopBits.OnePointFive), "1.5"),
        new(nameof(StopBits.Two), "2")
    ];

    /// <summary>校验位选项（值=Parity 名；展示同值，技术术语）</summary>
    private static readonly ChoiceOption[] ParityChoices =
    [
        new(nameof(Parity.None), nameof(Parity.None)),
        new(nameof(Parity.Odd), nameof(Parity.Odd)),
        new(nameof(Parity.Even), nameof(Parity.Even)),
        new(nameof(Parity.Mark), nameof(Parity.Mark)),
        new(nameof(Parity.Space), nameof(Parity.Space))
    ];

    /// <summary>流控选项（值=Handshake 名；展示用通用写法）</summary>
    private static readonly ChoiceOption[] FlowControlChoices =
    [
        new(nameof(Handshake.None), nameof(Handshake.None)),
        new(nameof(Handshake.XOnXOff), "XON/XOFF"),
        new(nameof(Handshake.RequestToSend), "RTS/CTS"),
        new(nameof(Handshake.RequestToSendXOnXOff), "RTS/CTS + XON/XOFF")
    ];

    /// <summary>串口名选项（运行时枚举本机串口，按名排序；无串口时为空列表，编辑器兜底显示当前配置值）</summary>
    private static IReadOnlyList<ChoiceOption> SerialPortChoices() =>
        SerialPort.GetPortNames()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static name => name, StringComparer.OrdinalIgnoreCase)
            .Select(static name => new ChoiceOption(name, name))
            .ToArray();

    /// <summary>布尔选项（ON/OFF 展示）</summary>
    private static readonly ChoiceOption[] BoolChoices =
    [
        new("true", "ON"),
        new("false", "OFF")
    ];

    /// <summary>
    /// 插件单例（App 层插件清单挂接用）。必须保持在所有被实例初始化器按值引用的
    /// 静态字段之后——类型初始化按声明顺序执行，提前声明会让描述符捕获到 null
    /// （G4-TH9110 设置页条件显隐失效的根因，护栏见 Th9110PluginDescriptorTests）。
    /// </summary>
    public static Th9110Plugin Instance { get; } = new();

    /// <inheritdoc />
    public IInstrumentDevice CreateInstrument(IServiceProvider services, InstrumentInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        Th9110ConnectionOptions options = new()
        {
            Mode = Th9110ConnectionOptions.ParseMode(
                InstrumentConfigReader.GetString(ConnectionProperties, config, "Mode")),
            PortName = InstrumentConfigReader.GetString(ConnectionProperties, config, "PortName"),
            BaudRate = InstrumentConfigReader.GetInt(ConnectionProperties, config, "BaudRate"),
            DataBits = Th9110ConnectionOptions.ParseDataBits(
                InstrumentConfigReader.GetString(ConnectionProperties, config, "DataBits")),
            StopBits = Th9110ConnectionOptions.ParseStopBits(
                InstrumentConfigReader.GetString(ConnectionProperties, config, "StopBits")),
            Parity = Th9110ConnectionOptions.ParseParity(
                InstrumentConfigReader.GetString(ConnectionProperties, config, "Parity")),
            Handshake = Th9110ConnectionOptions.ParseHandshake(
                InstrumentConfigReader.GetString(ConnectionProperties, config, "FlowControl")),
            IpAddress = InstrumentConfigReader.GetString(ConnectionProperties, config, "IpAddress"),
            TcpPort = InstrumentConfigReader.GetInt(ConnectionProperties, config, "TcpPort"),
            AutoSetBusTrigger = InstrumentConfigReader.GetBool(ConnectionProperties, config, "AutoSetBusTrigger"),
            CommandFormat = InstrumentCommandPropertyFactory.Read(ConnectionProperties, config, DefaultDelimiter)
        };

        options.Validate();
        Th9110Device device = new(config.Name, options);

        // 只读配置快照（设备主页配置参数区展示）
        device.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));

        return device;
    }
}
