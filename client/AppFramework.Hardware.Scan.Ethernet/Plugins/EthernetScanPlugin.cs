// ============================================================================
//  文件：EthernetScanPlugin.cs
//  说明：网口扫码枪插件描述符。同一插件支持客户端/服务器两种连接角色
//        （两个静态单例，TypeId/显示名不同），声明 IP/端口连接参数并
//        按配置创建 EthernetScanClient。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Scan.Abstractions;
using AppFramework.Hardware.Scan.Plugins;

namespace AppFramework.Hardware.Scan.Ethernet.Plugins
{
    /// <summary>
    /// 网口扫码枪插件描述符（客户端/服务器两个静态单例，App 层插件清单挂接用）。
    /// </summary>
    public sealed class EthernetScanPlugin : IScanPluginDescriptor
    {
        /// <summary>客户端角色单例（本机作为客户端连接扫码枪）</summary>
        public static EthernetScanPlugin ClientInstance { get; } =
            new(SocketConnectType.Client, HardwareDeviceTypes.ScanEthernetClient, "HSW_ScanPluginEthernetClient");

        /// <summary>服务器角色单例（本机作为服务器监听扫码枪连接）</summary>
        public static EthernetScanPlugin ServerInstance { get; } =
            new(SocketConnectType.Server, HardwareDeviceTypes.ScanEthernetServer, "HSW_ScanPluginEthernetServer");

        private readonly SocketConnectType _connectType;

        private EthernetScanPlugin(SocketConnectType connectType, string typeId, string displayNameKey)
        {
            _connectType = connectType;
            TypeId = typeId;
            DisplayNameKey = displayNameKey;
        }

        /// <inheritdoc />
        public string TypeId { get; }

        /// <inheritdoc />
        public string DisplayNameKey { get; }

        /// <summary>网口枪可向设备（或在线枪广播）发送触发指令，支持自动扫码</summary>
        public bool SupportsAutoScan => true;

        /// <inheritdoc />
        public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
        [
            new ConnectionPropertyDescriptor
            {
                Key = "IpAddress",
                DisplayNameKey = "CSV_ScannerIP",
                DefaultValue = "192.168.0.100"
            },
            new ConnectionPropertyDescriptor
            {
                Key = "Port",
                DisplayNameKey = "CSV_ScannerPort",
                Kind = PropertyEditorKind.Integer,
                DefaultValue = "4001",
                Min = 1,
                Max = 65535
            }
        ];

        /// <inheritdoc />
        public IScanClient CreateScanner(IServiceProvider services, ScanInstanceConfig config)
        {
            ArgumentNullException.ThrowIfNull(config);

            var client = new EthernetScanClient(
                config.Name,
                ScanConfigReader.GetString(ConnectionProperties, config, "IpAddress"),
                ScanConfigReader.GetInt(ConnectionProperties, config, "Port"),
                _connectType,
                TypeId,
                DisplayNameKey);

            // 只读配置快照（设备主页配置参数区展示）
            client.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));

            return client;
        }
    }
}
