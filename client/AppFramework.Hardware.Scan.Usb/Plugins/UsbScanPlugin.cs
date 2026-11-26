// ============================================================================
//  文件：UsbScanPlugin.cs
//  说明：USB 扫码枪插件描述符（键盘仿真）。无连接参数（设备枚举由系统完成），
//        出码间隔取实例强类型字段 WedgeBurstIntervalMs；运行时工厂按配置创建 UsbScanClient。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Scan.Abstractions;
using AppFramework.Hardware.Scan.Plugins;

namespace AppFramework.Hardware.Scan.Usb.Plugins
{
    /// <summary>
    /// USB 扫码枪插件描述符（静态单例，App 层插件清单挂接用）。
    /// </summary>
    public sealed class UsbScanPlugin : IScanPluginDescriptor
    {
        /// <summary>插件单例（App 层插件清单挂接用）</summary>
        public static UsbScanPlugin Instance { get; } = new();

        private UsbScanPlugin()
        {
        }

        /// <inheritdoc />
        public string TypeId => HardwareDeviceTypes.ScanUsb;

        /// <inheritdoc />
        public string DisplayNameKey => "HSW_ScanPluginUsb";

        /// <inheritdoc />
        public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } = [];

        /// <inheritdoc />
        public IScanClient CreateScanner(IServiceProvider services, ScanInstanceConfig config)
        {
            ArgumentNullException.ThrowIfNull(config);

            var client = new UsbScanClient(config.Name, config.WedgeBurstIntervalMs);

            // 只读配置快照（设备主页配置参数区展示；USB 无连接参数，快照为空）
            client.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));

            return client;
        }
    }
}
