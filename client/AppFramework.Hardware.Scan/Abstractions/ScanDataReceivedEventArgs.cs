
namespace AppFramework.Hardware.Scan.Abstractions
{
    /// <summary>
    /// 扫码数据接收事件参数（条码已清洗：去除回车换行与空白、过滤 NoRead 空码）。
    /// </summary>
    public sealed class ScanDataReceivedEventArgs : EventArgs
    {
        /// <param name="barcode">清洗后的条码</param>
        public ScanDataReceivedEventArgs(string barcode)
        {
            Barcode = barcode ?? throw new ArgumentNullException(nameof(barcode));
        }

        /// <summary>清洗后的条码</summary>
        public string Barcode { get; }
    }
}
