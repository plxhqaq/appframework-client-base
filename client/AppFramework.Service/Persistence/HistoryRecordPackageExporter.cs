using System.IO.Compression;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Service.History;
using AppFramework.Entity.History;
using AppFramework.Entity.History.Base;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 历史记录 Zip 打包导出器：将记录的持久化数据与截图打包为 Zip。
    /// 包内结构与历史记录页导出格式一致：根目录通用信息 CSV + 镜像测试数据目录
    /// （同序列号按完成时间顺序生成 SN、SN(1)… 目录）。
    /// </summary>
    public static class HistoryRecordPackageExporter
    {
        /// <summary>
        /// 打包导出历史记录为 Zip（覆盖已存在的目标文件）。
        /// </summary>
        /// <param name="historyRecordService">历史记录服务</param>
        /// <param name="records">待导出的记录集合</param>
        /// <param name="zipPath">Zip 输出路径</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <param name="modulePersistenceResolver">模块持久化声明解析器（为空时全部走框架默认导出）</param>
        public static async Task ExportZipAsync(
            IHistoryRecordService historyRecordService,
            IReadOnlyList<HistoryRecord> records,
            string zipPath,
            CancellationToken cancellationToken = default,
            Func<string, ModulePersistenceInfo?>? modulePersistenceResolver = null)
        {
            ArgumentNullException.ThrowIfNull(historyRecordService);
            ArgumentNullException.ThrowIfNull(records);
            ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);

            // 中间产物统一放 {app}\Temp（系统临时目录仅在 Temp 不可写时回退）
            string tempRoot = AppPathPlaceholder.CreateTempSubdirectory("ZipExport");
            try
            {
                // 根目录：通用信息 CSV（9 列基础 + 模块自定义扩展列，与列表导出共用 HistoryInfoColumnProvider）
                string infoFileName = LanguageManager.Instance["RQW_Export_ZipInfoFileName"];
                HistoryInfoColumnProvider.WriteCsv(records, Path.Combine(tempRoot, $"{infoFileName}.csv"));

                // 有持久化数据（payload 行）的记录：读 payload + 截图，镜像目录写入
                List<Guid> ids = records.Select(r => r.HistoryRecordId).ToList();
                var idsResult = await historyRecordService.GetHistoryRecordDataIdsAsync(ids).ConfigureAwait(false);
                IReadOnlySet<Guid> idsWithData = idsResult.IsSuccess && idsResult.Data is not null
                    ? new HashSet<Guid>(idsResult.Data)
                    : new HashSet<Guid>();

                Dictionary<string, (ModulePersistenceInfo? Info, List<ModuleSummaryRecord> Records)> summaryGroups =
                    new(StringComparer.OrdinalIgnoreCase);

                foreach (HistoryRecord record in records
                    .Where(r => idsWithData.Contains(r.HistoryRecordId))
                    .OrderBy(r => r.RecordTime))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    var dataResult = await historyRecordService.GetHistoryRecordDataAsync(record.HistoryRecordId).ConfigureAwait(false);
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
                        string moduleId = record.ModuleId ?? string.Empty;
                        ModulePersistenceInfo? moduleInfo = modulePersistenceResolver?.Invoke(moduleId);
                        ModuleRecordFileExporter.WriteRecord(
                            tempRoot,
                            record,
                            moduleId,
                            moduleInfo,
                            payload,
                            HistoryFileStorage.ResolveChartPng(data),
                            HistoryFileStorage.ResolvePanelPng(data));
                    }, cancellationToken).ConfigureAwait(false);

                    string groupModuleId = record.ModuleId ?? string.Empty;
                    if (!summaryGroups.TryGetValue(groupModuleId, out var summaryGroup))
                    {
                        summaryGroup = (modulePersistenceResolver?.Invoke(groupModuleId), []);
                        summaryGroups[groupModuleId] = summaryGroup;
                    }
                    summaryGroup.Records.Add(new ModuleSummaryRecord(
                        record.ArchiveName,
                        record.SerialNumber,
                        record.WorkStationNumber ?? string.Empty,
                        record.RecordTime,
                        payload,
                        payload.OverallOk,
                        record.RunTimeSeconds));
                }

                foreach ((ModulePersistenceInfo? info, List<ModuleSummaryRecord> summaryRecords) in summaryGroups.Values)
                {
                    if (info?.SummaryFileGenerator is null || summaryRecords.Count == 0)
                    {
                        continue;
                    }

                    ModuleSummaryGenerationContext summaryCtx = new(tempRoot, summaryRecords, AppendExisting: false);
                    IReadOnlyList<(string RelativePath, byte[] Content)> summaryFiles =
                        info.SummaryFileGenerator(summaryCtx);
                    if (summaryFiles.Count > 0)
                    {
                        TestDataFileWriter.WriteModuleContent(tempRoot, summaryFiles);
                    }
                }

                // 压缩（覆盖已存在的目标文件）
                if (File.Exists(zipPath))
                {
                    File.Delete(zipPath);
                }

                ZipFile.CreateFromDirectory(tempRoot, zipPath, CompressionLevel.Optimal, includeBaseDirectory: false);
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

        /// <summary>
        /// 反序列化持久化载荷：按 <paramref name="payloadVersion"/> 校验版本后解码（H7-B：1/2 均用 System.Text.Json，见 <see cref="PersistencePayloadCodec"/>）；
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

    }
}
