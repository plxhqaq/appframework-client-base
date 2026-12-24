using AppFramework.Core.Internationalization;
using AppFramework.Core.IO;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Entity.History;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence;

/// <summary>
/// 单条历史记录的导出落盘：模块声明自定义导出内容时按模块相对路径写入记录目录，
/// 否则回退框架默认持久化载荷镜像。历史页 Zip 导出与数据管理导出清理共用。
/// </summary>
internal static class ModuleRecordFileExporter
{
    public static void WriteRecord(
        string tempRoot,
        HistoryRecord record,
        string moduleId,
        ModulePersistenceInfo? moduleInfo,
        PersistencePayload payload,
        byte[]? chartPng,
        byte[]? panelPng)
    {
        IReadOnlyList<(string RelativePath, byte[] Content)> custom = moduleInfo?.ExportFileGenerator?.Invoke(
            new ModuleExportGenerationContext(
                moduleId,
                record.ArchiveName,
                record.SerialNumber,
                record.WorkStationNumber ?? string.Empty,
                record.RecordTime,
                record.TestFileSavePath,
                new GraphExecutionResult
                {
                    OverallOk = payload.OverallOk,
                    OverallLevel = payload.OverallLevel,
                    ItemResults = payload.ItemResults,
                },
                payload,
                chartPng,
                panelPng,
                ExtractCurves(payload))) ?? [];

        if (custom.Count > 0)
        {
            WriteModuleFiles(tempRoot, record, moduleInfo, custom);
            return;
        }

        TestRunFileContext context = new()
        {
            RootPath = tempRoot,
            ArchiveName = record.ArchiveName,
            StationNumber = ExtractStationNumber(record.WorkStationNumber),
            SerialNumber = record.SerialNumber,
            RecordTime = record.RecordTime,
            WriteRollingSummaries = true,
        };
        TestDataFileWriter.WriteRun(context, payload, PersistenceContentKind.All, chartPng, panelPng);
    }

    /// <summary>按模块声明的相对路径写入记录子目录；拒绝越出记录目录的路径。</summary>
    private static void WriteModuleFiles(
        string tempRoot,
        HistoryRecord record,
        ModulePersistenceInfo? moduleInfo,
        IReadOnlyList<(string RelativePath, byte[] Content)> files)
    {
        string root = Path.GetFullPath(tempRoot);
        string rootPrefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        string? relativeRunDirectory = moduleInfo?.RunDirectoryResolver?.Invoke(new ModuleRunLayoutGenerationContext(
            tempRoot,
            record.ArchiveName,
            record.SerialNumber,
            record.WorkStationNumber ?? string.Empty,
            record.RecordTime));
        string recordDirectory = string.IsNullOrWhiteSpace(relativeRunDirectory)
            ? Path.GetFullPath(Path.Combine(
                root,
                SanitizeSegment($"{record.RecordTime:yyyy-MM-dd_HHmmss}_{record.SerialNumber}_{record.HistoryRecordId.ToString("N")[..8]}", "Record")))
            : Path.GetFullPath(Path.Combine(root, relativeRunDirectory));
        if (recordDirectory.Equals(root, StringComparison.OrdinalIgnoreCase)
            || !recordDirectory.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
        {
            AppLogger.Warn($"模块导出目录路径越界，已跳过{LanguageManager.Instance["SY_Colon"]}{relativeRunDirectory}", category: LogCategory.Data);
            return;
        }

        Directory.CreateDirectory(recordDirectory);
        string prefix = recordDirectory.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

        foreach ((string relativePath, byte[] content) in files)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                continue;
            }

            string target = Path.GetFullPath(Path.Combine(recordDirectory, relativePath));
            if (!target.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                AppLogger.Warn($"模块导出文件路径越界，已跳过{LanguageManager.Instance["SY_Colon"]}{relativePath}", category: LogCategory.Data);
                continue;
            }

            string? directory = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            FileIo.WriteAllBytes(target, content);
        }
    }

    private static IReadOnlyDictionary<string, CurveData> ExtractCurves(PersistencePayload payload)
    {
        Dictionary<string, CurveData> curves = new(StringComparer.Ordinal);
        foreach (PersistenceEntry entry in payload.Entries)
        {
            if (entry.Kind == DataKind.Curve && entry.Curve is not null)
            {
                curves[entry.SourceName] = entry.Curve;
            }
        }

        return curves;
    }

    /// <summary>从「{N}#工位」格式的工位号提取数字（解析失败返回 0）</summary>
    private static int ExtractStationNumber(string? workStationNumber)
    {
        if (!string.IsNullOrEmpty(workStationNumber))
        {
            int separatorIndex = workStationNumber.IndexOf('#');
            string numberPart = separatorIndex > 0 ? workStationNumber[..separatorIndex] : workStationNumber;
            if (int.TryParse(numberPart, out int number))
            {
                return number;
            }
        }

        return 0;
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
}
