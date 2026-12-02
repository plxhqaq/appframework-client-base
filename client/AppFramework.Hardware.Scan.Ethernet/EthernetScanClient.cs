// ============================================================================
//  文件：EthernetScanClient.cs
//  说明：网口扫码枪客户端。包装 ScanUtils 以太网通道（客户端/服务器两种
//        连接角色），将扫码数据/错误事件转为统一硬件抽象事件与内存日志。
// ============================================================================

using AppFramework.Hardware.Scan.Abstractions;

namespace AppFramework.Hardware.Scan.Ethernet
{
    /// <summary>
    /// 网口扫码枪客户端（包装 <see cref="ScanUtils"/> 以太网通道）。
    /// </summary>
    public sealed class EthernetScanClient : ScanDeviceBase
    {
        private readonly string _ip;
        private readonly int _port;
        private readonly SocketConnectType _connectType;
        private readonly string? _triggerIp;
        private readonly int _triggerPort;
        private readonly SocketConnectType _triggerConnectType;

        /// <param name="name">实例名（全局唯一）</param>
        /// <param name="ip">扫码枪 IP 地址</param>
        /// <param name="port">扫码枪端口</param>
        /// <param name="connectType">连接角色（客户端/服务器）</param>
        /// <param name="typeId">插件类型标识（区分客户端/服务器）</param>
        /// <param name="displayTypeKey">类型显示名本地化资源键</param>
        /// <param name="triggerIp">独立触发连接 IP（可空；客户端留空=接收 IP，服务器留空=监听全部网卡）</param>
        /// <param name="triggerPort">独立触发连接端口（0 = 不启用独立触发连接，发送走接收连接）</param>
        /// <param name="triggerConnectType">独立触发连接角色（客户端=本机连枪发送；服务器=枪接入后广播发送）</param>
        public EthernetScanClient(
            string name,
            string ip,
            int port,
            SocketConnectType connectType,
            string typeId,
            string displayTypeKey,
            string? triggerIp = null,
            int triggerPort = 0,
            SocketConnectType triggerConnectType = SocketConnectType.Client)
            : base(name, typeId, displayTypeKey)
        {
            _ip = ip;
            _port = port;
            _connectType = connectType;
            _triggerIp = triggerIp;
            _triggerPort = triggerPort;
            _triggerConnectType = triggerConnectType;
        }

        /// <inheritdoc />
        protected override ScanUtils CreateScannerCore()
        {
            EthernetIPModel? trigger = null;
            if (_triggerPort > 0)
            {
                // 客户端角色留空 = 与接收 IP 相同；服务器角色留空 = 监听全部网卡
                string triggerAddress = _triggerIp ?? string.Empty;
                if (string.IsNullOrWhiteSpace(triggerAddress))
                {
                    triggerAddress = _triggerConnectType == SocketConnectType.Server ? "0.0.0.0" : _ip;
                }
                trigger = new EthernetIPModel(triggerAddress, _triggerPort, _triggerConnectType);
            }
            return new(new EthernetIPModel(_ip, _port, _connectType), trigger);
        }
    }
}
