using AppFramework.Service.Persistence;

namespace AppFramework.Service.Persistence.Exporters;

/// <summary>
/// CSV 导出格式提供者：将记录通用信息导出为 CSV 文件。
/// 逻辑从 RecordQueryViewModel.WriteHistoryInfoCsv 迁移而来。
/// </summary>
public sealed class CsvExportFormatProvider : IExportFormatProvider
{
    /// <inheritdoc />
    public string FormatId => "Csv";

    /// <inheritdoc />
    public string DisplayNameKey => "Csv";

    /// <inheritdoc />
    public Task ExportAsync(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Task.Run(() => HistoryInfoColumnProvider.WriteCsv(request.Records, request.OutputPath), request.CancellationToken);
    }
}
