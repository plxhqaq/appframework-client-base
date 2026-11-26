// ============================================================================
//  文件：UsbScanClient.cs
//  说明：USB 扫码枪客户端（键盘仿真）。包装 ScanUtils 无参构造通道，
//        将扫码数据/错误事件转为统一硬件抽象事件与内存日志。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Scan.Abstractions;

namespace AppFramework.Hardware.Scan.Usb
{
    /// <summary>
    /// USB 扫码枪客户端（包装 <see cref="ScanUtils"/> 无参构造通道，键盘仿真）。
    /// </summary>
    public sealed class UsbScanClient : ScanDeviceBase
    {
        private readonly int _wedgeBurstIntervalMs;

        /// <param name="name">实例名（全局唯一）</param>
        /// <param name="wedgeBurstIntervalMs">键盘仿真出码判定的相邻按键事件最大间隔毫秒
        /// （<see cref="ScanInstanceConfig.WedgeBurstIntervalMs"/>），用于避免人工快打被误判为扫码枪出码</param>
        public UsbScanClient(string name, int wedgeBurstIntervalMs)
            : base(name, HardwareDeviceTypes.ScanUsb, Plugins.UsbScanPlugin.Instance.DisplayNameKey)
        {
            _wedgeBurstIntervalMs = wedgeBurstIntervalMs;
        }

        /// <inheritdoc />
        /// <remarks>按实例配置的出码间隔建监听器（间隔越小越不会把手打误判成出码）。</remarks>
        protected override ScanUtils CreateScannerCore() => new(new KeyboardWedgeHookListener(_wedgeBurstIntervalMs));

        /// <summary>USB 键盘仿真枪无发送通道，不支持自动扫码触发</summary>
        public override bool SupportsAutoScan => false;
    }
}
