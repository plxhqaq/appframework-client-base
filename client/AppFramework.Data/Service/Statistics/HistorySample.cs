using AppFramework.Entity.History.Base;

namespace AppFramework.Data.Service.Statistics
{
    /// <summary>
    /// 历史记录统计投影：仅取分类与计数所需的字段（RecordTime + Result + ModuleId），
    /// 供统计服务流式重建，避免把整行历史（含长文本）加载进内存（F9）。
    /// </summary>
    public sealed class HistorySample
    {
        /// <summary>记录时刻</summary>
        public DateTime RecordTime { get; set; }

        /// <summary>测试结果</summary>
        public ResultType Result { get; set; }

        /// <summary>测试模块 ID（标识测试类型，用于按模块维度统计）</summary>
        public string ModuleId { get; set; } = string.Empty;
    }
}
