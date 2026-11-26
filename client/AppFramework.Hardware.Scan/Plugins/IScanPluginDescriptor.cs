
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Scan.Abstractions;

namespace AppFramework.Hardware.Scan.Plugins
{
    /// <summary>
    /// 扫码枪插件描述符：声明插件元数据（类型标识/显示名/连接参数元数据），
    /// 并提供运行时工厂（按配置创建扫码枪客户端实例）。
    /// 新增扫码枪类型时实现本接口，并在 App 层插件清单挂接其静态单例。
    /// </summary>
    public interface IScanPluginDescriptor
    {
        /// <summary>插件类型标识（与 ScanInstanceConfig.TypeId 匹配，见 HardwareDeviceTypes）</summary>
        string TypeId { get; }

        /// <summary>本地化显示名资源键（如 HSW_ScanPluginSerial）</summary>
        string DisplayNameKey { get; }

        /// <summary>插件声明的连接参数元数据列表（设置页动态表单与运行时解析依据）</summary>
        IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; }

        /// <summary>
        /// 是否支持自动扫码（可周期下发触发指令的枪才为 true；
        /// USB 键盘仿真等被动枪默认 false，设置页据此隐藏自动扫码配置块）。
        /// </summary>
        bool SupportsAutoScan => false;

        /// <summary>
        /// 运行时工厂：按配置创建扫码枪客户端实例，不建立连接。
        /// 由硬件引导服务在初始化与热重载时逐实例调用。
        /// </summary>
        /// <param name="services">服务提供者</param>
        /// <param name="config">扫码枪实例配置（名称 + 连接参数字典 + 取码方式）</param>
        IScanClient CreateScanner(IServiceProvider services, ScanInstanceConfig config);
    }
}
