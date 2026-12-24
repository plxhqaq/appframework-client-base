using System.IO.Compression;
using System.Text;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.IO;
using AppFramework.Core.Utils;
using AppFramework.Entity.History;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// C5: 历史记录文件存储辅助类。负责将 PayloadJson 与截图 BLOB 外写到磁盘文件，
    /// 以及按路径读取回内存。存储布局：%APPROOT%\Data\History\{HistoryRecordId:N}\
    /// <para>
    /// payload 以 <c>payload.json.gz</c>（GZip）落盘：曲线载荷 JSON 重复性高、压缩比大（通常 5–12×），
    /// 且它是无论实时存盘开关与否都会写的唯一常态落盘文件，压小它直接延长磁盘可支撑的历史存储期限。
    /// 读侧按扩展名自适应：<c>.gz</c> 解压、非 <c>.gz</c>（历史存量的 <c>payload.json</c>）按纯文本读，向后兼容。
    /// </para>
    /// </summary>
    public static class HistoryFileStorage
    {
        private const string LogSource = "HistoryFile";
        private const string PayloadFileName = "payload.json.gz";
        private const string ChartFileName = "chart.png";
        private const string PanelFileName = "panel.png";

        /// <summary>
        /// 历史记录数据文件的根目录（{app}\Data\History，统一取自 <see cref="AppPathPlaceholder.DefaultHistoryDirectory"/>）。
        /// </summary>
        public static string HistoryDataRoot => AppPathPlaceholder.DefaultHistoryDirectory;

        /// <summary>
        /// 获取指定记录的文件目录。
        /// </summary>
        public static string GetRecordDirectory(Guid historyRecordId) =>
            Path.Combine(HistoryDataRoot, historyRecordId.ToString("N"));

        /// <summary>
        /// 将 payload JSON 与截图写入文件，返回相对于 HistoryDataRoot 的路径片段。
        /// 写入失败不抛异常（仅记日志），调用方应回退为内联存储。
        /// </summary>
        /// <returns>(payloadRelativePath, chartRelativePath, panelRelativePath) 任何一项写入失败时为 null</returns>
        public static (string? PayloadPath, string? ChartPath, string? PanelPath) WriteFiles(
            Guid historyRecordId, string payloadJson, byte[]? chartPng, byte[]? panelPng)
        {
            string dir = GetRecordDirectory(historyRecordId);
            string? payloadRel = null;
            string? chartRel = null;
            string? panelRel = null;

            try
            {
                FileIo.CreateDirectory(dir);

                // 写 payload（GZip 压缩，曲线 JSON 压缩比通常 5–12×）
                string payloadFile = Path.Combine(dir, PayloadFileName);
                WriteGzippedText(payloadFile, payloadJson);
                payloadRel = $"{historyRecordId:N}/{PayloadFileName}";

                // 写 chart
                if (chartPng is not null && chartPng.Length > 0)
                {
                    FileIo.WriteAllBytes(Path.Combine(dir, ChartFileName), chartPng);
                    chartRel = $"{historyRecordId:N}/{ChartFileName}";
                }

                // 写 panel
                if (panelPng is not null && panelPng.Length > 0)
                {
                    FileIo.WriteAllBytes(Path.Combine(dir, PanelFileName), panelPng);
                    panelRel = $"{historyRecordId:N}/{PanelFileName}";
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[C5] 写入历史文件失败 ID={historyRecordId}: {ex.Message}", ex, LogSource, category: LogCategory.Data);
                // 返回已写入的部分，调用方决定是内联还是重试
            }

            return (payloadRel, chartRel, panelRel);
        }

        /// <summary>
        /// 按相对路径读取文件内容（string）。路径无效或文件不存在返回 null。
        /// </summary>
        public static string? ReadPayload(string? relativePath)
        {
            if (string.IsNullOrEmpty(relativePath))
            {
                return null;
            }
            try
            {
                string fullPath = Path.Combine(HistoryDataRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
                if (!FileIo.Exists(fullPath))
                    return null;
                // 按扩展名自适应：.gz 解压（新版）；其余按纯文本读（历史存量 payload.json，向后兼容）
                return fullPath.EndsWith(".gz", StringComparison.OrdinalIgnoreCase)
                    ? ReadGzippedText(fullPath)
                    : FileIo.ReadAllText(fullPath);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[C5] 读取 Payload 文件失败: {relativePath}, {ex.Message}", ex, LogSource, category: LogCategory.Data);
                return null;
            }
        }

        /// <summary>
        /// 按相对路径读取二进制文件。路径无效或文件不存在返回 null。
        /// </summary>
        public static byte[]? ReadImage(string? relativePath)
        {
            if (string.IsNullOrEmpty(relativePath))
            {
                return null;
            }
            try
            {
                string fullPath = Path.Combine(HistoryDataRoot, relativePath.Replace('/', Path.DirectorySeparatorChar));
                return FileIo.Exists(fullPath) ? FileIo.ReadAllBytes(fullPath) : null;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[C5] 读取图片文件失败: {relativePath}, {ex.Message}", ex, LogSource, category: LogCategory.Data);
                return null;
            }
        }

        /// <summary>
        /// 解析 HistoryRecordData 的有效 PayloadJson（优先从文件读取，回退内联字段）。
        /// </summary>
        public static string? ResolvePayloadJson(HistoryRecordData data)
        {
            if (!string.IsNullOrEmpty(data.PayloadFilePath))
            {
                string? fromFile = ReadPayload(data.PayloadFilePath);
                if (fromFile is not null)
                {
                    return fromFile;
                }
            }
            return data.PayloadJson;
        }

        /// <summary>
        /// 解析 HistoryRecordData 的有效图表 PNG（优先从文件读取，回退内联字段）。
        /// </summary>
        public static byte[]? ResolveChartPng(HistoryRecordData data)
        {
            if (!string.IsNullOrEmpty(data.ChartFilePath))
            {
                byte[]? fromFile = ReadImage(data.ChartFilePath);
                if (fromFile is not null)
                {
                    return fromFile;
                }
            }
            return data.ScreenshotChartPng;
        }

        /// <summary>
        /// 解析 HistoryRecordData 的有效面板 PNG（优先从文件读取，回退内联字段）。
        /// </summary>
        public static byte[]? ResolvePanelPng(HistoryRecordData data)
        {
            if (!string.IsNullOrEmpty(data.PanelFilePath))
            {
                byte[]? fromFile = ReadImage(data.PanelFilePath);
                if (fromFile is not null)
                {
                    return fromFile;
                }
            }
            return data.ScreenshotPanelPng;
        }

        // ── GZip 辅助 ──────────────────────────────────────────────────────

        /// <summary>将 UTF-8 文本以 GZip 压缩写入文件（无 BOM；payload 通常 &lt;1MB，先转字节再写流，内存安全）。</summary>
        private static void WriteGzippedText(string path, string text)
        {
            byte[] bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
            FileIo.WriteStream(path, stream =>
            {
                using GZipStream gz = new(stream, CompressionLevel.Optimal, leaveOpen: true);
                gz.Write(bytes, 0, bytes.Length);
            });
        }

        /// <summary>从 GZip 文件读回 UTF-8 文本。</summary>
        private static string ReadGzippedText(string path)
        {
            byte[] compressed = FileIo.ReadAllBytes(path);
            using MemoryStream input = new(compressed);
            using GZipStream gz = new(input, CompressionMode.Decompress);
            using StreamReader sr = new(gz, Encoding.UTF8);
            return sr.ReadToEnd();
        }

        /// <summary>
        /// 删除指定记录的文件夹（清理时调用）。
        /// </summary>
        public static void DeleteRecordFiles(Guid historyRecordId)
        {
            try
            {
                string dir = GetRecordDirectory(historyRecordId);
                if (Directory.Exists(dir))
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"[C5] 删除历史文件目录失败 ID={historyRecordId}: {ex.Message}", ex, LogSource, category: LogCategory.Data);
            }
        }
    }
}
