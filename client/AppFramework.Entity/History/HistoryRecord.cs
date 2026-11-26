using System.ComponentModel.DataAnnotations;
using AppFramework.Entity.History.Base;

namespace AppFramework.Entity.History
{
    public class HistoryRecord
    {
        /// <summary>
        /// 历史记录ID
        /// </summary>
        [Key]
        public Guid HistoryRecordId { get; set; }

        public ResultType Result { get; set; } = ResultType.None;

        public string ResultLevel { get; set; } = string.Empty;

        public string SerialNumber { get; set; } = string.Empty;

        public string WorkStationNumber { get; set; } = string.Empty;

        public string ArchiveName { get; set; } = string.Empty;

        public DateTime RecordTime { get; set; } = DateTime.Now;

        private double runTimeSeconds = 0;
        public double RunTimeSeconds { get => Math.Round(runTimeSeconds < 0 ? 0 : runTimeSeconds, 3); set => runTimeSeconds = Math.Round(value < 0 ? 0 : value, 3); }

        public string TestFileSavePath { get; set; } = string.Empty;

        /// <summary>测试模块 ID（标识测试类型）</summary>
        public string ModuleId { get; set; } = string.Empty;

        /// <summary>操作/测试用户名</summary>
        public string OperatorName { get; set; } = string.Empty;

        //public HistoryRecordData Data { get; set; } = new HistoryRecordData();
    }
}
