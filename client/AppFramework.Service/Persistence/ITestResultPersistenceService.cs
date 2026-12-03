using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 测试结果持久化上下文：一次测试完成时交给 <see cref="ITestResultPersistenceService"/> 的全部素材。
    /// </summary>
    public sealed class TestResultPersistenceContext
    {
        /// <summary>
        /// 工位号（1 起）
        /// </summary>
        public int StationNumber { get; init; }

        /// <summary>
        /// 工位名称（日志用）
        /// </summary>
        public string StationName { get; init; } = string.Empty;

        /// <summary>
        /// 产品序列号（可为空，落盘时用时间戳兜底）
        /// </summary>
        public string? SerialNumber { get; init; }

        /// <summary>
        /// 档案名（可为空）
        /// </summary>
        public string? ArchiveName { get; init; }

        /// <summary>
        /// 测试开始时间（清零检查状态进入时刻）
        /// </summary>
        public DateTime? StartedAt { get; init; }

        /// <summary>
        /// 测试完成时间
        /// </summary>
        public DateTime? FinishedAt { get; init; }

        /// <summary>
        /// 数据链执行结果（null 或空曲线时跳过保存）
        /// </summary>
        public GraphExecutionResult? ExecutionResult { get; init; }

        /// <summary>
        /// 图表截图 PNG（可为空）
        /// </summary>
        public byte[]? ChartPng { get; init; }

        /// <summary>
        /// 工位面板截图 PNG（可为空）
        /// </summary>
        public byte[]? PanelPng { get; init; }

        /// <summary>测试模块 ID</summary>
        public string ModuleId { get; init; } = string.Empty;

        /// <summary>
        /// 档案「浮点数精度」生效的小数位数：非 null 时持久化载荷内所有浮点
        /// 按 Math.Round 收敛到该位数（落库 JSON 与落盘文件同口径）；
        /// 上传载荷（<c>ResultUploadPayloadAssembler</c>）复用同一字段，保证本地与下游一致；
        /// null = 不取整（保存原始 double）。由调用方按档案开关填入。
        /// </summary>
        public int? SavedValueDecimalPlaces { get; init; }

        /// <summary>操作/测试用户名</summary>
        public string OperatorName { get; init; } = string.Empty;

        /// <summary>
        /// 历史记录的测试文件路径覆盖值（模块自行落盘的固定格式文件路径；null = 使用框架实时存盘目录）。
        /// 传空字符串表示模块未产出文件，记录路径留空。
        /// </summary>
        public string? TestFileSavePathOverride { get; init; }
    }

    /// <summary>
    /// 测试结果持久化服务。无论「测试数据实时存盘」开关是否开启，都向数据库总保存
    /// HistoryRecord + HistoryRecordData（载荷 JSON 与双截图 BLOB）；开关仅控制磁盘文件是否落盘。
    /// </summary>
    public interface ITestResultPersistenceService
    {
        /// <summary>
        /// 保存一次测试结果。全链路异常隔离，绝不向调用方抛出（失败仅记日志）。
        /// 返回 <see cref="PersistenceSaveResult"/> 供 UI 层判断是否弹粘滞卡片上报落盘失败；持久化失败不影响测试流程。
        /// </summary>
        /// <param name="context">持久化上下文</param>
        Task<PersistenceSaveResult> SaveAsync(TestResultPersistenceContext context);
    }
}
