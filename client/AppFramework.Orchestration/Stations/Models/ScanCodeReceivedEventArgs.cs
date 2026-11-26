// ============================================================================
//  文件：ScanCodeReceivedEventArgs.cs
//  说明：扫码枪成功接收序列号事件参数。ScanManager 在条码清洗通过并确定投递
//        目标（非抢占）或抢占广播成功（目标工位待 PLC 选定）后触发，UI 层据
//        此弹出右下角扫码成功卡片；StationName 为空表示抢占广播时尚未确定工位。
// ============================================================================

namespace AppFramework.Orchestration.Stations.Models
{
    /// <summary>扫码枪成功接收序列号事件参数</summary>
    public sealed class ScanCodeReceivedEventArgs : EventArgs
    {
        /// <summary>目标工位名（抢占广播时尚未领取，为 null）</summary>
        public string? StationName { get; init; }

        /// <summary>扫码枪名称</summary>
        public required string ScannerName { get; init; }

        /// <summary>接收到的序列号（清洗后的条码）</summary>
        public required string Serial { get; init; }
    }
}
