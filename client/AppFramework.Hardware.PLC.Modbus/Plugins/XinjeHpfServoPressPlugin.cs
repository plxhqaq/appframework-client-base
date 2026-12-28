// ============================================================================
//  文件：XinjeHpfServoPressPlugin.cs
//  说明：信捷 HPF 伺服专机（伺服压机）插件描述符。
//        压机的物理链路就是一条 Modbus-RTU 串口，故连接参数元数据与类型级
//        基础设施注册**直接转调** ModbusRtuPlcPlugin，避免串口/波特率/站号
//        这套元数据在工程内出现第二份定义（两份必然漂移）。
//        运行时工厂把 ServoPressInstanceConfig 转成临时的 PlcConnectionConfig
//        交给 RTU 插件创建内层客户端，再由 ServoPressDevice 包装成独立硬件。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Plugins;
using AppFramework.Hardware.PLC.ServoPress;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.PLC.Modbus.Plugins;

/// <summary>
/// 信捷 HPF 伺服压机插件描述符（静态单例，App 层插件数组挂接用）。
/// </summary>
public sealed class XinjeHpfServoPressPlugin : IServoPressPluginDescriptor
{
    private static readonly ChoiceOption[] BoolChoices =
    [
        new("true", "ON"),
        new("false", "OFF")
    ];

    private static readonly IReadOnlySet<string> TrueValues =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "true" };

    /// <summary>
    /// 插件单例（App 层插件清单挂接用）。必须保持在所有被实例初始化器按值引用的
    /// 静态字段之后——类型初始化按声明顺序执行，提前声明会让描述符捕获到 null。
    /// </summary>
    public static XinjeHpfServoPressPlugin Instance { get; } = new();

    private XinjeHpfServoPressPlugin()
    {
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.XinjeHpfServoPress;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginXinjeHpfServoPress";

    /// <summary>
    /// 连接参数元数据与 RTU PLC 同构（物理链路即一条 RTU 串口），并追加压机专用
    /// “接口类型”项：默认 RS485，RS232 为厂商内置调试接口可配置。
    /// </summary>
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } = BuildConnectionProperties();

    private static IReadOnlyList<ConnectionPropertyDescriptor> BuildConnectionProperties()
    {
        List<ConnectionPropertyDescriptor> list =
        [
            .. ModbusRtuPlcPlugin.Instance.ConnectionProperties.Where(p => p.Key is
                "PortName" or "BaudRate" or "DataBits" or "Parity" or "StopBits" or "Station" or "ConnectTimeoutMs" or "RtsEnable" or "HeartbeatAddress"),
            new ConnectionPropertyDescriptor
            {
                Key = "ReceiveTimeoutMs",
                DisplayNameKey = "HSW_ReceiveTimeout",
                Kind = PropertyEditorKind.Integer,
                DefaultValue = "300",
                Min = 100,
                Max = 2000
            },
            new ConnectionPropertyDescriptor
            {
                Key = "RetryCount",
                DisplayNameKey = "HSW_ServoPressRetryCount",
                Kind = PropertyEditorKind.Integer,
                DefaultValue = "2",
                Min = 0,
                Max = 5
            },
            new ConnectionPropertyDescriptor
            {
                Key = "InterfaceType",
                DisplayNameKey = "HSW_ServoPressInterfaceType",
                Kind = PropertyEditorKind.Choice,
                DefaultValue = "RS485",
                ChoicesProvider = static () =>
                [
                    new ChoiceOption("RS485", "RS485"),
                    new ChoiceOption("RS232", "RS232")
                ]
            },
            new ConnectionPropertyDescriptor
            {
                Key = "SecondaryPortEnabled",
                DisplayNameKey = "HSW_ServoPressSecondaryPortEnabled",
                Kind = PropertyEditorKind.Choice,
                DefaultValue = "false",
                ChoicesProvider = static () => BoolChoices
            },
            new ConnectionPropertyDescriptor
            {
                Key = "SecondaryInterfaceType",
                DisplayNameKey = "HSW_ServoPressSecondaryInterfaceType",
                Kind = PropertyEditorKind.Choice,
                DefaultValue = "RS232",
                ChoicesProvider = static () =>
                [
                    new ChoiceOption("RS232", "RS232"),
                    new ChoiceOption("RS485", "RS485")
                ],
                VisibleWhenKey = "SecondaryPortEnabled",
                VisibleWhenValues = TrueValues
            },
            new ConnectionPropertyDescriptor
            {
                Key = "SecondaryPortName",
                DisplayNameKey = "HSW_ServoPressSecondaryPortName",
                Kind = PropertyEditorKind.Text,
                DefaultValue = "COM2",
                VisibleWhenKey = "SecondaryPortEnabled",
                VisibleWhenValues = TrueValues
            }
        ];
        return list;
    }

    /// <summary>类型级基础设施（串口通讯依赖）与 RTU PLC 共用，转调即可。</summary>
    /// <remarks>
    /// 必须经接口转调：<see cref="ModbusRtuPlcPlugin"/> 用的是接口默认实现，
    /// 类本身没有同名成员，直接调用会 CS1061。
    /// </remarks>
    public void RegisterInfrastructure(IServiceCollection services)
        => ((IPlcPluginDescriptor)ModbusRtuPlcPlugin.Instance).RegisterInfrastructure(services);

    /// <inheritdoc />
    public IServoPressDevice CreateServoPress(IServiceProvider services, ServoPressInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(config);

        // 专用 Modbus-RTU 帧引擎 + 优先级调度（连续块读/写，无 HSL 20ms 发送静默）
        XinjeHpfServoPressOptions options = XinjeHpfServoPressOptions.FromSettings(config.Name, config.Settings);
        XinjeHpfServoPressTransport transport = new(options)
        {
            AutoStart = config.AutoStart,
            AutoReconnect = config.AutoReconnect,
            ReconnectIntervalSeconds = config.ReconnectIntervalSeconds
        };

        return new ServoPressDevice(
            config.Name,
            config.TypeId,
            DisplayNameKey,
            transport,
            config.ParametersJson);
    }
}
