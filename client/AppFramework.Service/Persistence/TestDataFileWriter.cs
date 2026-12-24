using System.Globalization;
using System.Text;
using AppFramework.Core.Internationalization;
using AppFramework.Core.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Persistence.Writers;

namespace AppFramework.Service.Persistence
{
    /// <summary>
    /// 测试结果文件上下文（实时存盘与 Zip 打包导出共用）。
    /// </summary>
    public sealed class TestRunFileContext
    {
        /// <summary>
        /// 保存根路径（SoftwareSettings.SaveFilePath）
        /// </summary>
        public string RootPath { get; init; } = string.Empty;

        /// <summary>
        /// 档案名（为空时目录名用「无档案」）
        /// </summary>
        public string? ArchiveName { get; init; }

        /// <summary>
        /// 工位号（1 起，目录名形如「1#工位」）
        /// </summary>
        public int StationNumber { get; init; }

        /// <summary>
        /// 产品序列号（为空时用完成时间戳兜底）
        /// </summary>
        public string? SerialNumber { get; init; }

        /// <summary>
        /// 测试完成时间（决定日期目录、目录序号分配与汇总行时间）
        /// </summary>
        public DateTime RecordTime { get; init; } = DateTime.Now;

        /// <summary>
        /// 是否追加滚动汇总（工位日汇总 + 每日总汇总；实时存盘与历史 Zip 导出启用）
        /// </summary>
        public bool WriteRollingSummaries { get; init; }
    }

    /// <summary>
    /// 测试数据文件写入协调器（静态、无状态）。
    /// 按 contentKinds 调度各内置写入器，将一次测试的
    /// 曲线/点/数值/详细数据与截图写入独立目录，并向汇总 CSV 追加一行。
    /// 实时存盘与 Zip 打包导出共用本类，保证两种输出结构完全一致。
    /// <para>
    /// 模块自定义文件内容（IModuleFileContentProvider）由上层服务层调度写入，
    /// 不在此协调器内直接引用模块接口，以避免 Service ↔ Module 循环依赖。
    /// </para>
    /// </summary>
    public static class TestDataFileWriter
    {
        /// <summary>
        /// 写入一次测试的全部文件（向后兼容入口，等价于 contentKinds=All）。
        /// </summary>
        /// <param name="context">文件上下文</param>
        /// <param name="payload">持久化载荷（测试项全集 + 持久化条目）</param>
        /// <param name="chartPng">图表截图 PNG（可为 null）</param>
        /// <param name="panelPng">工位面板截图 PNG（可为 null）</param>
        /// <returns>本次测试的序号目录完整路径</returns>
        public static string WriteRun(TestRunFileContext context, PersistencePayload payload, byte[]? chartPng, byte[]? panelPng)
        {
            return WriteRun(context, payload, PersistenceContentKind.All, chartPng, panelPng);
        }

        /// <summary>
        /// 写入一次测试的内置文件内容，按 contentKinds 调度各内置写入器。
        /// 模块自定义内容（IModuleFileContentProvider）由调用方（TestResultPersistenceService）
        /// 在调用本方法前后另行调度写入。
        /// </summary>
        /// <param name="context">文件上下文</param>
        /// <param name="payload">持久化载荷</param>
        /// <param name="contentKinds">由框架按模块声明+档案配置计算的内容类别</param>
        /// <param name="chartPng">图表截图 PNG（可为 null）</param>
        /// <param name="panelPng">工位面板截图 PNG（可为 null）</param>
        /// <returns>本次测试的序号目录完整路径</returns>
        public static string WriteRun(
            TestRunFileContext context,
            PersistencePayload payload,
            PersistenceContentKind contentKinds,
            byte[]? chartPng,
            byte[]? panelPng)
        {
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(payload);

            string runDirectory = CreateRunDirectory(context);
            WriteDefaultContent(runDirectory, context, payload, contentKinds, chartPng, panelPng);
            return runDirectory;
        }

        /// <summary>
        /// 创建并返回本次测试的序号目录（{RootPath}\{档案}\{yyyy}\{MM}\{dd}\{N}#工位\测试结果\{SN}）。
        /// 供模块自定义存盘内容复用框架统一的目录与重名序号分配口径。
        /// </summary>
        public static string CreateRunDirectory(TestRunFileContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            string serial = ResolveSerial(context);
            string archive = ResolveArchive(context);
            string baseDirectory = BuildRunBasePath(context.RootPath, archive, context.StationNumber, context.RecordTime);
            Directory.CreateDirectory(baseDirectory);

            // 重复序列号按测试结束时间顺序加序号：SN → SN(1) → SN(2)…
            string directoryName = WriterHelpers.SanitizeFileName(serial);
            string runDirectory = Path.Combine(baseDirectory, AllocateRunDirectoryName(baseDirectory, directoryName));
            Directory.CreateDirectory(runDirectory);
            return runDirectory;
        }

        /// <summary>
        /// 向已创建的运行目录写入框架默认存盘模板（曲线/点/数值/详细数据/截图/合成 Excel/汇总及滚动汇总）。
        /// </summary>
        public static void WriteDefaultContent(
            string runDirectory,
            TestRunFileContext context,
            PersistencePayload payload,
            PersistenceContentKind contentKinds,
            byte[]? chartPng,
            byte[]? panelPng)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(runDirectory);
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(payload);

            WriteContent(
                runDirectory,
                context,
                payload,
                contentKinds,
                chartPng,
                panelPng,
                ResolveArchive(context),
                ResolveSerial(context));
        }

        private static string ResolveSerial(TestRunFileContext context) =>
            string.IsNullOrWhiteSpace(context.SerialNumber)
                ? context.RecordTime.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
                : context.SerialNumber.Trim();

        private static string ResolveArchive(TestRunFileContext context) =>
            string.IsNullOrWhiteSpace(context.ArchiveName) ? WriterHelpers.NoArchiveFolderName : context.ArchiveName.Trim();

        /// <summary>
        /// 直接向指定目录写入一轮测试的完整内容（不分层建目录、不分配序号目录）。
        /// 供「测试预览」等需要按存盘结构导出到自选目录的场景使用，内容与 <see cref="WriteRun"/> 完全一致。
        /// </summary>
        /// <param name="runDirectory">目标运行目录（不存在时自动创建）</param>
        /// <param name="context">文件上下文（取序列号/时间/滚动汇总开关）</param>
        /// <param name="payload">持久化载荷</param>
        /// <param name="contentKinds">内容类别</param>
        /// <param name="chartPng">图表截图 PNG（可为 null）</param>
        /// <param name="panelPng">面板截图 PNG（可为 null）</param>
        /// <returns>实际写入的运行目录</returns>
        public static string WriteRunAt(
            string runDirectory,
            TestRunFileContext context,
            PersistencePayload payload,
            PersistenceContentKind contentKinds,
            byte[]? chartPng,
            byte[]? panelPng)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(runDirectory);
            ArgumentNullException.ThrowIfNull(context);
            ArgumentNullException.ThrowIfNull(payload);

            string serial = string.IsNullOrWhiteSpace(context.SerialNumber)
                ? context.RecordTime.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
                : context.SerialNumber.Trim();
            string archive = string.IsNullOrWhiteSpace(context.ArchiveName)
                ? WriterHelpers.NoArchiveFolderName
                : context.ArchiveName.Trim();

            Directory.CreateDirectory(runDirectory);
            WriteContent(runDirectory, context, payload, contentKinds, chartPng, panelPng, archive, serial);
            return runDirectory;
        }

        /// <summary>按内容类别调度各内置写入器（<see cref="WriteRun"/> 与 <see cref="WriteRunAt"/> 共用主体）。</summary>
        private static void WriteContent(
            string runDirectory,
            TestRunFileContext context,
            PersistencePayload payload,
            PersistenceContentKind contentKinds,
            byte[]? chartPng,
            byte[]? panelPng,
            string archive,
            string serial)
        {
            // ── 曲线数据 ──────────────────────────────────────
            if (contentKinds.HasFlag(PersistenceContentKind.CurveData))
            {
                CurveDataFileWriter.Write(runDirectory, payload);
            }

            // ── 点数据 ────────────────────────────────────────
            if (contentKinds.HasFlag(PersistenceContentKind.PointData))
            {
                PointDataFileWriter.Write(runDirectory, payload);
            }

            // ── 数值数据 ──────────────────────────────────────
            if (contentKinds.HasFlag(PersistenceContentKind.ValueData))
            {
                var valueRows = ValueDataFileWriter.CollectValueRows(payload.Entries);
                ValueDataFileWriter.Write(runDirectory, valueRows);
            }

            // ── 详细数据 ──────────────────────────────────────
            if (contentKinds.HasFlag(PersistenceContentKind.TestItemDetail))
            {
                TestItemDetailFileWriter.Write(runDirectory, payload);
            }

            // ── 截图 ──────────────────────────────────────────
            if (contentKinds.HasFlag(PersistenceContentKind.ChartScreenshot)
                || contentKinds.HasFlag(PersistenceContentKind.PanelScreenshot))
            {
                // 内置写入器同时处理图表与面板截图（按 null 跳过无截图的）
                ScreenshotFileWriter.Write(runDirectory, chartPng, panelPng);
            }

            // ── 数据图片合成 Excel ────────────────────────────
            if (contentKinds.HasFlag(PersistenceContentKind.CompositeExcel))
            {
                CompositeExcelWriter.Write(runDirectory, Path.GetFileName(runDirectory), payload, chartPng, panelPng);
            }

            // ── 汇总 CSV ──────────────────────────────────────
            if (contentKinds.HasFlag(PersistenceContentKind.Summary))
            {
                SummaryCsvWriter.AppendSummary(runDirectory, Path.GetFileName(runDirectory), serial, payload, context.RecordTime);
                if (context.WriteRollingSummaries)
                {
                    SummaryCsvWriter.AppendRollingSummaries(context, archive, serial, payload);
                }
            }
        }

        /// <summary>
        /// 组装一轮测试的基准目录路径（与 <see cref="WriteRun"/> 目录结构同一口径）：
        /// {RootPath}\{档案名}\{yyyy}\{MM}\{dd}\{N}#工位\测试结果（archiveName 传原文，内部清洗）。
        /// </summary>
        public static string BuildRunBasePath(string rootPath, string archiveName, int stationNumber, DateTime recordTime)
        {
            string archive = string.IsNullOrWhiteSpace(archiveName) ? WriterHelpers.NoArchiveFolderName : archiveName.Trim();
            return Path.Combine(
                rootPath,
                WriterHelpers.SanitizeFileName(archive),
                recordTime.ToString("yyyy", CultureInfo.InvariantCulture),
                recordTime.ToString("MM", CultureInfo.InvariantCulture),
                recordTime.ToString("dd", CultureInfo.InvariantCulture),
                string.Format(LanguageManager.Instance["TFW_StationSuffix"], stationNumber),
                WriterHelpers.ResultFolderName);
        }

        /// <summary>
        /// 预检序列号将分配的目录名（与 <see cref="AllocateRunDirectoryName"/> 同语义，供 UI 重号提示）：
        /// 无同名目录 → 裸名；已有 SN/SN(n) → 下一序号 SN(n+1)。只读扫描不创建目录；基准目录不存在时返回裸名。
        /// </summary>
        /// <param name="rootPath">保存根路径（SoftwareSettings.SaveFilePath）</param>
        /// <param name="archiveName">档案名（空=无档案）</param>
        /// <param name="stationNumber">工位号（1 起）</param>
        /// <param name="serial">产品序列号（调用方保证非空；空串时返回空串）</param>
        /// <param name="recordTime">测试完成时间（决定日期目录）</param>
        /// <returns>将分配的序号目录名（非完整路径）</returns>
        public static string ResolveRunDirectoryName(
            string rootPath, string archiveName, int stationNumber, string serial, DateTime recordTime)
        {
            string directoryName = WriterHelpers.SanitizeFileName(serial ?? string.Empty);
            if (directoryName.Length == 0)
            {
                return string.Empty;
            }

            string baseDirectory = BuildRunBasePath(rootPath, archiveName, stationNumber, recordTime);
            if (!Directory.Exists(baseDirectory))
            {
                return directoryName;
            }

            return AllocateRunDirectoryName(baseDirectory, directoryName);
        }

        /// <summary>
        /// 将模块提供者的文件内容条目写入运行目录。
        /// 供上层服务层调用，将 IModuleFileContentProvider 产出的 FileContentItem 落盘。
        /// </summary>
        /// <param name="runDirectory">本轮测试的序号目录路径</param>
        /// <param name="items">模块提供者生成的文件内容条目</param>
        public static void WriteModuleContent(string runDirectory, IReadOnlyList<(string RelativePath, byte[] Content)> items)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(runDirectory);
            ArgumentNullException.ThrowIfNull(items);

            string root = Path.GetFullPath(runDirectory);
            string prefix = root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            foreach (var item in items)
            {
                if (string.IsNullOrWhiteSpace(item.RelativePath))
                {
                    continue;
                }

                string fullPath = Path.GetFullPath(Path.Combine(root, item.RelativePath));
                if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException($"模块存盘文件路径越界：{item.RelativePath}");
                }

                string? dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrEmpty(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                FileIo.WriteAllBytes(fullPath, item.Content);
            }
        }

        /// <summary>
        /// 分配序列号目录名：扫描基准目录下名为 {SN} 或 {SN}(N) 的子文件夹，
        /// 均无 → 裸名（首次）；存在 → {SN}(最大序号+1)。
        /// 裸名计为序号 0（镜像老程序 GetMaxIndexByDirNameInDirPath 语义，不使用「运行轮次」命名）。
        /// <para>internal 供老结构批量导出（LegacyTestDataFileWriter）复用同一去重口径。</para>
        /// </summary>
        internal static string AllocateRunDirectoryName(string baseDirectory, string directoryName)
        {
            int maxIndex = -1;
            foreach (string existing in Directory.GetDirectories(baseDirectory))
            {
                string name = Path.GetFileName(existing);
                if (name.Equals(directoryName, StringComparison.OrdinalIgnoreCase))
                {
                    maxIndex = Math.Max(maxIndex, 0);
                    continue;
                }

                if (name.Length > directoryName.Length + 2
                    && name.StartsWith(directoryName + "(", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(")", StringComparison.Ordinal))
                {
                    string digits = name[(directoryName.Length + 1)..^1];
                    if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                    {
                        maxIndex = Math.Max(maxIndex, index);
                    }
                }
            }

            return maxIndex < 0 ? directoryName : $"{directoryName}({maxIndex + 1})";
        }
    }
}
