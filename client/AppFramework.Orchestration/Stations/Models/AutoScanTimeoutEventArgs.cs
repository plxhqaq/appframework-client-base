// ============================================================================
//  文件：AutoScanTimeoutEventArgs.cs
//  说明：自动扫码触发超时事件参数。ScanManager 的触发任务在超时（且状态机
//        未被条码消费）后回退工位状态，并以本参数通知 UI 层提示。
// ============================================================================

namespace AppFramework.Orchestration.Stations.Models
{
    /// <summary>自动扫码触发超时事件参数</summary>
    public sealed class AutoScanTimeoutEventArgs : EventArgs
    {
        /// <summary>发生超时的工位名（UI 按工位匹配后提示）</summary>
        public required string StationName { get; init; }
    }
}
