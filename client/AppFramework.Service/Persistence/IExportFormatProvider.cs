using AppFramework.Data.Service.History;
using AppFramework.Entity.History;

namespace AppFramework.Service.Persistence;

/// <summary>
/// 导出格式提供者接口。
/// 模块可通过 DI 贡献额外的导出格式。
/// </summary>
public interface IExportFormatProvider
{
    /// <summary>格式标识（如 "zip" / "csv" / "xlsx"）</summary>
    string FormatId { get; }

    /// <summary>本地化显示名键</summary>
    string DisplayNameKey { get; }

    /// <summary>执行导出，返回实际产出的文件路径（Zip 可能按测试类型拆成多个）。</summary>
    Task<IReadOnlyList<string>> ExportAsync(ExportRequest request);
}

/// <summary>导出请求</summary>
public record ExportRequest(
    string OutputPath,
    IReadOnlyList<HistoryRecord> Records,
    IHistoryRecordService HistoryRecordService,
    CancellationToken CancellationToken = default
);
