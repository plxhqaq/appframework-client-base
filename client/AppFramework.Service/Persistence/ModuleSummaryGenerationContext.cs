using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence
{
    /// <summary>模块汇总中的单次测试记录（Service 层值对象，由组合根适配到 Module 层）。</summary>
    public sealed record ModuleSummaryRecord(
        string ArchiveName,
        string SerialNumber,
        string StationNumber,
        DateTime RecordTime,
        PersistencePayload? Payload,
        bool OverallOk,
        double RunTimeSeconds = 0);

    /// <summary>
    /// 模块分层汇总文件生成的运行时上下文（实时存盘追加 / Zip 导出全量生成），
    /// 定义在 Service 层以避免 Service → Module 循环引用。
    /// </summary>
    public sealed record ModuleSummaryGenerationContext(
        string RootPath,
        IReadOnlyList<ModuleSummaryRecord> Records,
        bool AppendExisting);
}
