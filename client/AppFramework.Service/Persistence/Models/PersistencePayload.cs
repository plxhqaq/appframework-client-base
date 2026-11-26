using AppFramework.Data.Processing.Models;

namespace AppFramework.Service.Persistence.Models
{
    /// <summary>
    /// 测试数据持久化载荷。测试完成后序列化写入 HistoryRecordData.PayloadJson，
    /// 是历史查询预览与 Zip 打包导出的唯一数据来源。
    /// </summary>
    public sealed class PersistencePayload
    {
        /// <summary>
        /// 载荷格式版本
        /// </summary>
        public int Version { get; set; } = 1;

        /// <summary>
        /// 保存时间（测试完成时间）
        /// </summary>
        public DateTime SavedAt { get; set; }

        /// <summary>
        /// 整体判定结果
        /// </summary>
        public bool OverallOk { get; set; }

        /// <summary>
        /// 总等级（无匹配为 null）
        /// </summary>
        public string? OverallLevel { get; set; }

        /// <summary>
        /// 测试项子集（总览/汇总/详细数据；仅包含产出节点直接连到数据持久化节点的项，按 SortNumber 升序）
        /// </summary>
        public List<TestItemResult> ItemResults { get; set; } = [];

        /// <summary>
        /// 持久化工具输出条目（曲线/点/数值/字符串/测试项）
        /// </summary>
        public List<PersistenceEntry> Entries { get; set; } = [];

        /// <summary>测试模块 ID</summary>
        public string ModuleId { get; set; } = string.Empty;

        /// <summary>操作/测试用户名</summary>
        public string OperatorName { get; set; } = string.Empty;
    }
}
