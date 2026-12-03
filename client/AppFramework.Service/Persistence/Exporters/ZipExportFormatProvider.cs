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
/// Zip 打包导出格式提供者：按测试类型分组，每类记录打一个 Zip。
/// 组内记录的目录结构由模块声明（<see cref="ModulePersistenceInfo.ExportFileGenerator"/>）决定；
/// 模块未声明时回退框架默认的持久化载荷镜像。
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

        List<string> outputs = new(groups.Count);
        bool split = groups.Count > 1;
        string outputDirectory = Path.GetDirectoryName(Path.GetFullPath(request.OutputPath))
            ?? AppPathPlaceholder.CreateTempSubdirectory("ZipExportOut");
        string stem = Path.GetFileNameWithoutExtension(request.OutputPath);

        foreach (ModuleGroup group in groups)
        {
            request.CancellationToken.ThrowIfCancellationRequested();
            string path = split
                ? UniquePath(Path.Combine(outputDirectory, $"{stem}_{SanitizeSegment(ResolveDisplayName(group.ModuleId), "Module")}.zip"))
                : request.OutputPath;
            await ExportGroupAsync(request, group, path).ConfigureAwait(false);
            outputs.Add(path);
        }

        return outputs;
    }

    private async Task ExportGroupAsync(ExportRequest request, ModuleGroup group, string outputPath)
    {
        // 中间产物统一放 {app}\Temp（系统临时目录仅在 Temp 不可写时回退）
        string tempRoot = AppPathPlaceholder.CreateTempSubdirectory("ZipExport");
        try
        {
            // 根目录：通用信息 CSV（列表导出同等 9 列）
            string infoFileName = LanguageManager.Instance["RQW_Export_ZipInfoFileName"];
            HistoryInfoColumnProvider.WriteCsv(group.Records, Path.Combine(tempRoot, $"{infoFileName}.csv"));

            // 有持久化数据（payload 行）的记录：读 payload + 截图，按模块声明或默认镜像写入
            List<Guid> ids = group.Records.Select(r => r.HistoryRecordId).ToList();
            var idsResult = await request.HistoryRecordService.GetHistoryRecordDataIdsAsync(ids).ConfigureAwait(false);
            IReadOnlySet<Guid> idsWithData = idsResult.IsSuccess && idsResult.Data is not null
                ? new HashSet<Guid>(idsResult.Data)
                : new HashSet<Guid>();

            ModulePersistenceInfo? moduleInfo = _modulePersistenceResolver?.Invoke(group.ModuleId);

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
                await Task.Run(() =>
                {
                    PersistencePayload payload = DeserializePayload(record, HistoryFileStorage.ResolvePayloadJson(data) ?? string.Empty, data.PayloadVersion) ?? new PersistencePayload();
                    byte[]? chartPng = HistoryFileStorage.ResolveChartPng(data);
                    byte[]? panelPng = HistoryFileStorage.ResolvePanelPng(data);

                    IReadOnlyList<(string RelativePath, byte[] Content)> custom = moduleInfo?.ExportFileGenerator?.Invoke(
                        new ModuleExportGenerationContext(
                            group.ModuleId,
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
                        WriteModuleFiles(tempRoot, record, custom);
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
                }, request.CancellationToken).ConfigureAwait(false);
            }

            // 压缩（覆盖已存在的目标文件）
            if (File.Exists(outputPath))
            {
                File.Delete(outputPath);
            }

            System.IO.Compression.ZipFile.CreateFromDirectory(tempRoot, outputPath, System.IO.Compression.CompressionLevel.Optimal, includeBaseDirectory: false);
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

    /// <summary>按模块声明的相对路径写入记录子目录；拒绝越出记录目录的路径。</summary>
    private static void WriteModuleFiles(
        string tempRoot,
        HistoryRecord record,
        IReadOnlyList<(string RelativePath, byte[] Content)> files)
    {
        string recordDirectory = Path.GetFullPath(Path.Combine(
            tempRoot,
            SanitizeSegment($"{record.RecordTime:yyyy-MM-dd_HHmmss}_{record.SerialNumber}_{record.HistoryRecordId.ToString("N")[..8]}", "Record")));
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

            File.WriteAllBytes(target, content);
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

    /// <summary>
    /// 从「{N}#工位」格式的工位号提取数字（解析失败返回 0）
    /// </summary>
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

    private static string UniquePath(string path)
    {
        if (!File.Exists(path))
        {
            return path;
        }

        string directory = Path.GetDirectoryName(path)!;
        string stem = Path.GetFileNameWithoutExtension(path);
        string extension = Path.GetExtension(path);
        for (int index = 1; ; index++)
        {
            string candidate = Path.Combine(directory, $"{stem}({index}){extension}");
            if (!File.Exists(candidate))
            {
                return candidate;
            }
        }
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
