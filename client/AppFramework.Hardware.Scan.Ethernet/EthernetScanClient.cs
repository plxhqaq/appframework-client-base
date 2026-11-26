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

        /// <param name="name">实例名（全局唯一）</param>
        /// <param name="ip">扫码枪 IP 地址</param>
        /// <param name="port">扫码枪端口</param>
        /// <param name="connectType">连接角色（客户端/服务器）</param>
        /// <param name="typeId">插件类型标识（区分客户端/服务器）</param>
        /// <param name="displayTypeKey">类型显示名本地化资源键</param>
        public EthernetScanClient(
            string name, string ip, int port, SocketConnectType connectType, string typeId, string displayTypeKey)
            : base(name, typeId, displayTypeKey)
        {
            _ip = ip;
            _port = port;
            _connectType = connectType;
        }

        /// <inheritdoc />
        protected override ScanUtils CreateScannerCore() =>
            new(new EthernetIPModel(_ip, _port, _connectType));
    }
}
