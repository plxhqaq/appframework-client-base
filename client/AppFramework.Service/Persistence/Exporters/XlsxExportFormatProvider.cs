using AppFramework.Service.Persistence;
using MiniExcelLibs;

namespace AppFramework.Service.Persistence.Exporters;

/// <summary>
/// XLSX 导出格式提供者：将记录通用信息导出为 Excel 文件。
/// 逻辑从 RecordQueryViewModel 的 MiniExcel.SaveAs 调用迁移而来。
/// </summary>
public sealed class XlsxExportFormatProvider : IExportFormatProvider
{
    /// <inheritdoc />
    public string FormatId => "Xlsx";

    /// <inheritdoc />
    public string DisplayNameKey => "Xlsx";

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ExportAsync(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        await Task.Run(() =>
        {
            MiniExcel.SaveAs(request.OutputPath, HistoryInfoColumnProvider.BuildRows(request.Records));
        }, request.CancellationToken).ConfigureAwait(false);
        return [request.OutputPath];
    }
}
