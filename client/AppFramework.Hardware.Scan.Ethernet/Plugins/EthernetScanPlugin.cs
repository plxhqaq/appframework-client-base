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
        /// <summary>触发连接方式：共用接收连接（缺省，沿用历史行为）</summary>
        private const string TriggerLinkShared = "Shared";

        /// <summary>触发连接方式：独立 TCP 连接（收发分离的枪型）</summary>
        private const string TriggerLinkSeparate = "Separate";

        /// <summary>触发连接角色：客户端（本机连接扫码枪触发端口发送）</summary>
        private const string TriggerRoleClient = "Client";

        /// <summary>触发连接角色：服务器（扫码枪接入本机，发送时向在线连接广播）</summary>
        private const string TriggerRoleServer = "Server";

        /// <summary>触发连接方式下拉选项（值=落库文本；展示经资源键本地化）</summary>
        private static readonly ChoiceOption[] TriggerLinkChoices =
        [
            new(TriggerLinkShared, TriggerLinkShared) { DisplayKey = "HSW_ScanTriggerLinkShared" },
            new(TriggerLinkSeparate, TriggerLinkSeparate) { DisplayKey = "HSW_ScanTriggerLinkSeparate" }
        ];

        /// <summary>触发连接角色下拉选项（值=落库文本；展示经资源键本地化）</summary>
        private static readonly ChoiceOption[] TriggerRoleChoices =
        [
            new(TriggerRoleClient, TriggerRoleClient) { DisplayKey = "HSW_ScanTriggerRoleClient" },
            new(TriggerRoleServer, TriggerRoleServer) { DisplayKey = "HSW_ScanTriggerRoleServer" }
        ];

        /// <summary>独立触发连接参数组的条件可见性（触发连接方式 = 独立 TCP 连接时显示）</summary>
        private static readonly IReadOnlySet<string> SeparateTriggerLinks =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase) { TriggerLinkSeparate };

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
            },
            new ConnectionPropertyDescriptor
            {
                Key = "TriggerLink",
                DisplayNameKey = "HSW_ScanTriggerLink",
                Kind = PropertyEditorKind.Choice,
                DefaultValue = TriggerLinkShared,
                ChoicesProvider = static () => TriggerLinkChoices,
                AutoScanSection = true
            },
            new ConnectionPropertyDescriptor
            {
                Key = "TriggerRole",
                DisplayNameKey = "HSW_ScanTriggerRole",
                Kind = PropertyEditorKind.Choice,
                DefaultValue = TriggerRoleClient,
                ChoicesProvider = static () => TriggerRoleChoices,
                VisibleWhenKey = "TriggerLink",
                VisibleWhenValues = SeparateTriggerLinks,
                AutoScanSection = true
            },
            new ConnectionPropertyDescriptor
            {
                Key = "TriggerIpAddress",
                DisplayNameKey = "HSW_ScanTriggerIp",
                DefaultValue = string.Empty,
                VisibleWhenKey = "TriggerLink",
                VisibleWhenValues = SeparateTriggerLinks,
                AutoScanSection = true
            },
            new ConnectionPropertyDescriptor
            {
                Key = "TriggerPort",
                DisplayNameKey = "HSW_ScanTriggerPort",
                Kind = PropertyEditorKind.Integer,
                DefaultValue = "4002",
                Min = 1,
                Max = 65535,
                VisibleWhenKey = "TriggerLink",
                VisibleWhenValues = SeparateTriggerLinks,
                AutoScanSection = true
            }
        ];

        /// <inheritdoc />
        public IScanClient CreateScanner(IServiceProvider services, ScanInstanceConfig config)
        {
            ArgumentNullException.ThrowIfNull(config);

            bool separateTrigger = string.Equals(
                ScanConfigReader.GetString(ConnectionProperties, config, "TriggerLink"),
                TriggerLinkSeparate,
                StringComparison.OrdinalIgnoreCase);
            bool triggerServer = separateTrigger && string.Equals(
                ScanConfigReader.GetString(ConnectionProperties, config, "TriggerRole"),
                TriggerRoleServer,
                StringComparison.OrdinalIgnoreCase);

            var client = new EthernetScanClient(
                config.Name,
                ScanConfigReader.GetString(ConnectionProperties, config, "IpAddress"),
                ScanConfigReader.GetInt(ConnectionProperties, config, "Port"),
                _connectType,
                TypeId,
                DisplayNameKey,
                separateTrigger ? ScanConfigReader.GetString(ConnectionProperties, config, "TriggerIpAddress") : null,
                separateTrigger ? ScanConfigReader.GetInt(ConnectionProperties, config, "TriggerPort") : 0,
                triggerServer ? SocketConnectType.Server : SocketConnectType.Client);

            // 只读配置快照（设备主页配置参数区展示）
            client.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));

            return client;
        }
    }
}
