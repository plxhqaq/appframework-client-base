using System.ComponentModel.DataAnnotations;

namespace AppFramework.Entity.History
{
    /// <summary>
    /// 历史记录持久化数据。与 <see cref="HistoryRecord"/> 按主键一一对应，不建导航与外键，
    /// 避免触碰既有历史记录实体的表结构。
    /// C5: 新记录将 PayloadJson 与截图 BLOB 外移到文件系统，库中只存路径 + 摘要。
    /// 旧字段保留以维持 schema 兼容，新记录写入时 PayloadJson/BLOB 可为 null。
    /// </summary>
    public class HistoryRecordData
    {
        /// <summary>
        /// 对应的历史记录ID（主键，与 HistoryRecord.HistoryRecordId 相同）
        /// </summary>
        [Key]
        public Guid HistoryRecordId { get; set; }

        /// <summary>
        /// 持久化载荷 JSON（内联存储，仅当 <see cref="PayloadFilePath"/> 为 null 时有效）
        /// </summary>
        public string? PayloadJson { get; set; }

        /// <summary>
        /// C5: 载荷 JSON 文件路径（相对于应用根 DataDirectory，为 null 表示仍使内联 PayloadJson）
        /// </summary>
        public string? PayloadFilePath { get; set; }

        /// <summary>
        /// 载荷格式版本，供将来兼容升级
        /// </summary>
        public int PayloadVersion { get; set; } = 1;

        /// <summary>
        /// 图表截图 PNG（内联存储，仅当 <see cref="ChartFilePath"/> 为 null 时有效）
        /// </summary>
        public byte[]? ScreenshotChartPng { get; set; }

        /// <summary>
        /// 工位面板截图 PNG（内联存储，仅当 <see cref="PanelFilePath"/> 为 null 时有效）
        /// </summary>
        public byte[]? ScreenshotPanelPng { get; set; }

        /// <summary>
        /// C5: 图表截图文件路径（相对于应用根 DataDirectory）
        /// </summary>
        public string? ChartFilePath { get; set; }

        /// <summary>
        /// C5: 面板截图文件路径（相对于应用根 DataDirectory）
        /// </summary>
        public string? PanelFilePath { get; set; }

        /// <summary>
        /// 创建时间
        /// </summary>
        public DateTime CreateTime { get; set; } = DateTime.Now;
    }
}
