using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Service.History;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using AppFramework.Service.Persistence.Models;

// 访问同级的 TestDataFileWriter / TestRunFileContext / HistoryInfoColumnProvider
using AppFramework.Service.Persistence;

namespace AppFramework.Service.Persistence.Exporters;

/// <summary>
/// Zip 打包导出格式提供者：单个 Zip 包内按测试类型分总目录，通用信息 CSV 位于各类型根目录；
/// 各类型详细目录结构由模块声明（<see cref="ModulePersistenceInfo.RunDirectoryResolver"/> /
/// <see cref="ModulePersistenceInfo.ExportFileGenerator"/>）决定，与实时存盘保持一致。
/// </summary>
public sealed class ZipExportFormatProvider : IExportFormatProvider
{
    private readonly Func<string, ModulePersistenceInfo?>? _modulePersistenceResolver;
    private readonly Func<string, string>? _moduleDisplayNameResolver;

    public ZipExportFormatProvider()
    {
    }

    public ZipExportFormatProvider(
        Func<string, ModulePersistenceInfo?>? modulePersistenceResolver,
        Func<string, string>? moduleDisplayNameResolver)
    {
        _modulePersistenceResolver = modulePersistenceResolver;
        _moduleDisplayNameResolver = moduleDisplayNameResolver;
    }

    /// <inheritdoc />
    public string FormatId => "Zip";

    /// <inheritdoc />
    public string DisplayNameKey => "Zip";

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ExportAsync(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        List<ModuleGroup> groups = GroupByModule(request.Records);
        if (groups.Count == 0)
        {
            return [];
        }

        // 中间产物统一放 {app}\Temp（系统临时目录仅在 Temp 不可写时回退）
        string tempRoot = AppPathPlaceholder.CreateTempSubdirectory("ZipExport");
        try
        {
            HashSet<string> usedFolders = new(StringComparer.OrdinalIgnoreCase);
            foreach (ModuleGroup group in groups)
            {
                request.CancellationToken.ThrowIfCancellationRequested();
                string folderName = UniqueFolderName(
                    SanitizeSegment(ResolveDisplayName(group.ModuleId), "Module"), usedFolders);
                string typeRoot = Path.Combine(tempRoot, folderName);
                Directory.CreateDirectory(typeRoot);
                await WriteGroupAsync(request, group, typeRoot).ConfigureAwait(false);
            }

            string outputPath = request.OutputPath;
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }

            System.IO.Compression.ZipFile.CreateFromDirectory(tempRoot, outputPath, System.IO.Compression.CompressionLevel.Optimal, includeBaseDirectory: false);
            return [outputPath];
        }
        finally
        {
            try
            {
                if (Directory.Exists(tempRoot))
                {
                    Directory.Delete(tempRoot, true);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"Zip 导出临时目录清理失败{LanguageManager.Instance["SY_Colon"]}{ex.Message}", category: LogCategory.Data);
            }
        }
    }

    private async Task WriteGroupAsync(ExportRequest request, ModuleGroup group, string typeRoot)
    {
        // 类型总目录根：通用信息 CSV（应用 DataGrid 同列）
        string infoFileName = LanguageManager.Instance["RQW_Export_ZipInfoFileName"];
        HistoryInfoColumnProvider.WriteCsv(group.Records, Path.Combine(typeRoot, $"{infoFileName}.csv"));

        // 有持久化数据（payload 行）的记录：读 payload + 截图，按模块声明或默认镜像写入
        List<Guid> ids = group.Records.Select(r => r.HistoryRecordId).ToList();
        var idsResult = await request.HistoryRecordService.GetHistoryRecordDataIdsAsync(ids).ConfigureAwait(false);
        IReadOnlySet<Guid> idsWithData = idsResult.IsSuccess && idsResult.Data is not null
            ? new HashSet<Guid>(idsResult.Data)
            : new HashSet<Guid>();

        ModulePersistenceInfo? moduleInfo = _modulePersistenceResolver?.Invoke(group.ModuleId);
        List<ModuleSummaryRecord> summaryRecords = [];

        foreach (HistoryRecord record in group.Records
            .Where(r => idsWithData.Contains(r.HistoryRecordId))
            .OrderBy(r => r.RecordTime))
        {
            request.CancellationToken.ThrowIfCancellationRequested();

            var dataResult = await request.HistoryRecordService.GetHistoryRecordDataAsync(record.HistoryRecordId).ConfigureAwait(false);
            if (!dataResult.IsSuccess || dataResult.Data is null)
            {
                continue;
            }

            // 单条读取 + 后台写入：大 payload/截图不阻塞 UI，内存峰值单条
            HistoryRecordData data = dataResult.Data;
            PersistencePayload payload = new();
            await Task.Run(() =>
            {
                payload = DeserializePayload(record, HistoryFileStorage.ResolvePayloadJson(data) ?? string.Empty, data.PayloadVersion) ?? new PersistencePayload();
                ModuleRecordFileExporter.WriteRecord(
                    typeRoot,
                    record,
                    group.ModuleId,
                    moduleInfo,
                    payload,
                    HistoryFileStorage.ResolveChartPng(data),
                    HistoryFileStorage.ResolvePanelPng(data));
            }, request.CancellationToken).ConfigureAwait(false);
            summaryRecords.Add(new ModuleSummaryRecord(
                record.ArchiveName,
                record.SerialNumber,
                record.WorkStationNumber ?? string.Empty,
                record.RecordTime,
                payload,
                payload.OverallOk,
                record.RunTimeSeconds));
        }

        if (moduleInfo?.SummaryFileGenerator is not null && summaryRecords.Count > 0)
        {
            ModuleSummaryGenerationContext summaryCtx = new(typeRoot, summaryRecords, AppendExisting: false);
            IReadOnlyList<(string RelativePath, byte[] Content)> summaryFiles =
                moduleInfo.SummaryFileGenerator(summaryCtx);
            if (summaryFiles.Count > 0)
            {
                TestDataFileWriter.WriteModuleContent(typeRoot, summaryFiles);
            }
        }
    }

    private static List<ModuleGroup> GroupByModule(IReadOnlyList<HistoryRecord> records)
    {
        return [.. records
            .GroupBy(record => record.ModuleId ?? string.Empty, StringComparer.OrdinalIgnoreCase)
            .Select(group => new ModuleGroup(group.Key, [.. group.OrderBy(record => record.RecordTime)]))
            .OrderBy(group => group.Records[0].RecordTime)];
    }

    private string ResolveDisplayName(string moduleId)
    {
        if (_moduleDisplayNameResolver is not null)
        {
            string name = _moduleDisplayNameResolver(moduleId);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return string.IsNullOrWhiteSpace(moduleId) ? "Module" : moduleId;
    }

    /// <summary>
    /// 反序列化持久化载荷：按 <paramref name="payloadVersion"/> 分支解码（H7-B：1=Newtonsoft、≥2=STJ，见 <see cref="PersistencePayloadCodec"/>）；
    /// JSON 为空或解析失败返回 null（失败仅记日志，由调用方决定提示）
    /// </summary>
    private static PersistencePayload? DeserializePayload(HistoryRecord record, string payloadJson, int payloadVersion)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return null;
        }

        try
        {
            return PersistencePayloadCodec.Deserialize(payloadJson, payloadVersion);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"{LanguageManager.Instance["RQW_Preview_PayloadInvalid"]}({record.SerialNumber}){LanguageManager.Instance["SY_Colon"]}{ex.Message}", category: LogCategory.Data);
            return null;
        }
    }

    private static string UniqueFolderName(string name, HashSet<string> used)
    {
        string candidate = name;
        for (int index = 2; !used.Add(candidate); index++)
        {
            candidate = $"{name}_{index}";
        }
        return candidate;
    }

    private static string SanitizeSegment(string value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        char[] invalid = Path.GetInvalidFileNameChars();
        return string.Concat(value.Select(character => invalid.Contains(character) ? '_' : character)).Trim().TrimEnd('.');
    }

    private sealed record ModuleGroup(string ModuleId, List<HistoryRecord> Records);
}
