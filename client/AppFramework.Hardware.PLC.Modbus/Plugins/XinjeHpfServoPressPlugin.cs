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
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.PLC.Plugins;
using AppFramework.Hardware.PLC.ServoPress;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Hardware.PLC.Modbus.Plugins;

/// <summary>
/// 信捷 HPF 伺服压机插件描述符（静态单例，App 层插件数组挂接用）。
/// </summary>
public sealed class XinjeHpfServoPressPlugin : IServoPressPluginDescriptor
{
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
    /// 连接参数元数据与 RTU PLC 完全同构（物理链路即一条 RTU 串口）：
    /// 转调而非复制，保证设置页字段与运行时解析始终一致。
    /// </summary>
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties
        => ModbusRtuPlcPlugin.Instance.ConnectionProperties;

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

        // 连接参数逐字段语义与 RTU PLC 一致，故借道 RTU 插件构造内层客户端；
        // TypeId 固定为 ModbusRtu（路由到 RTU 工厂），Name 沿用压机实例名。
        var plcConfig = new PlcConnectionConfig
        {
            Name = config.Name,
            TypeId = HardwareDeviceTypes.ModbusRtu,
            Settings = config.Settings,
            AutoStart = config.AutoStart,
            AutoReconnect = config.AutoReconnect,
            ReconnectIntervalSeconds = config.ReconnectIntervalSeconds
        };

        IPlcClient client = ModbusRtuPlcPlugin.Instance.CreatePlc(services, plcConfig);

        return new ServoPressDevice(
            config.Name,
            config.TypeId,
            DisplayNameKey,
            client,
            config.ParametersJson);
    }
}
