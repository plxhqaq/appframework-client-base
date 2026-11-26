// ============================================================================
//  文件：SerialScanClient.cs
//  说明：串口扫码枪客户端。包装 ScanUtils 串口通道，将扫码数据/错误事件
//        转为统一硬件抽象事件与内存日志（连接模板见 ScanDeviceBase）。
// ============================================================================

using System.IO.Ports;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Scan.Abstractions;

namespace AppFramework.Hardware.Scan.Serial
{
    /// <summary>
    /// 串口扫码枪客户端（包装 <see cref="ScanUtils"/> 串口通道）。
    /// </summary>
    public sealed class SerialScanClient : ScanDeviceBase
    {
        private readonly string _portName;
        private readonly int _baudRate;
        private readonly int _dataBits;
        private readonly StopBits _stopBits;
        private readonly Parity _parity;

        /// <param name="name">实例名（全局唯一）</param>
        /// <param name="portName">串口名（如 COM1）</param>
        /// <param name="baudRate">波特率</param>
        /// <param name="dataBits">数据位</param>
        /// <param name="stopBits">停止位</param>
        /// <param name="parity">校验位</param>
        public SerialScanClient(
            string name, string portName, int baudRate, int dataBits, StopBits stopBits, Parity parity)
            : base(name, HardwareDeviceTypes.ScanSerial, Plugins.SerialScanPlugin.Instance.DisplayNameKey)
        {
            _portName = portName;
            _baudRate = baudRate;
            _dataBits = dataBits;
            _stopBits = stopBits;
            _parity = parity;
        }

        /// <inheritdoc />
        protected override ScanUtils CreateScannerCore() =>
            new(_portName, _baudRate, _dataBits, _stopBits, _parity);
    }
}
