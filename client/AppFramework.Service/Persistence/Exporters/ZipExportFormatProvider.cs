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
/// Zip 打包导出格式提供者：将记录的持久化数据与截图打包为 Zip。
/// 逻辑从 RecordQueryViewModel.ExportZipPackageAsync 迁移而来。
/// </summary>
public sealed class ZipExportFormatProvider : IExportFormatProvider
{
    /// <inheritdoc />
    public string FormatId => "Zip";

    /// <inheritdoc />
    public string DisplayNameKey => "Zip";

    /// <inheritdoc />
    public async Task ExportAsync(ExportRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // 中间产物统一放 {app}\Temp（系统临时目录仅在 Temp 不可写时回退）
        string tempRoot = AppPathPlaceholder.CreateTempSubdirectory("ZipExport");
        try
        {
            // 根目录：通用信息 CSV（列表导出同等 9 列）
            string infoFileName = LanguageManager.Instance["RQW_Export_ZipInfoFileName"];
            HistoryInfoColumnProvider.WriteCsv(request.Records, Path.Combine(tempRoot, $"{infoFileName}.csv"));

            // 有持久化数据（payload 行）的记录：读 payload + 截图，镜像目录写入
            List<Guid> ids = request.Records.Select(r => r.HistoryRecordId).ToList();
            var idsResult = await request.HistoryRecordService.GetHistoryRecordDataIdsAsync(ids).ConfigureAwait(false);
            IReadOnlySet<Guid> idsWithData = idsResult.IsSuccess && idsResult.Data is not null
                ? new HashSet<Guid>(idsResult.Data)
                : new HashSet<Guid>();

            foreach (HistoryRecord record in request.Records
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
                    TestRunFileContext context = new()
                    {
                        RootPath = tempRoot,
                        ArchiveName = record.ArchiveName,
                        StationNumber = ExtractStationNumber(record.WorkStationNumber),
                        SerialNumber = record.SerialNumber,
                        RecordTime = record.RecordTime,
                        WriteRollingSummaries = true,
                    };
                    TestDataFileWriter.WriteRun(context, payload, PersistenceContentKind.All, HistoryFileStorage.ResolveChartPng(data), HistoryFileStorage.ResolvePanelPng(data));
                }, request.CancellationToken).ConfigureAwait(false);
            }

            // 压缩（覆盖已存在的目标文件）
            if (File.Exists(request.OutputPath))
            {
                File.Delete(request.OutputPath);
            }

            System.IO.Compression.ZipFile.CreateFromDirectory(tempRoot, request.OutputPath, System.IO.Compression.CompressionLevel.Optimal, includeBaseDirectory: false);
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
}
