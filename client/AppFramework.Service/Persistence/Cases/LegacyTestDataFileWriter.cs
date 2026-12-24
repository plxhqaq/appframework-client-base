using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Core.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;
using AppFramework.Service.Persistence.Models;
using AppFramework.Service.Persistence.Writers;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 老程序存盘结构写入器：复刻老程序的完整 5 类产物。
    /// <list type="number">
    /// <item>{详细数据}\运行轮次_{n}.csv —— 总曲线明细（三列：时间/X/Y，3 位小数）</item>
    /// <item>{详细数据}\运行轮次_{n}_原始数据.csv —— 导入源曲线（重算前，便于追溯）</item>
    /// <item>{图像存档}\运行轮次_{n}.png —— 整机工位面板复刻图（没有面板图时不建目录）</item>
    /// <item>{数据图片合成文件}\运行轮次{n}.xlsx —— 嵌面板图（老程序文件名无下划线）</item>
    /// <item>{SN}_汇总数据.csv —— 复用框架汇总写入器，但按老程序列布局（测试轮次 + 荷重/角度 双列）</item>
    /// </list>
    /// <para>
    /// 与当前结构的差异：<b>没有</b> yyyy/MM/dd 日期目录；曲线明细全部落在 <see cref="CaseCurveFileSchema.FolderName"/> 下；
    /// 目录名/文件名格式/列头由模块适配器声明，本类只负责"按声明写"。
    /// </para>
    /// </summary>
    internal static class LegacyTestDataFileWriter
    {
        /// <summary>
        /// 老程序曲线明细的「无时间列」回退口径：CurveData 带采集时间轴（老程序存盘曲线）时原样用，
        /// 只有引擎新算出的曲线（没有时间轴）才按 1 点/毫秒的名义采样间隔生成「第 0 点起累计毫秒」。
        /// <para>internal：老结构 xlsx（LegacyCompositeExcelWriter）用同一口径，两份产物时间列才对得上。</para>
        /// </summary>
        internal const double SampleIntervalMs = 1d;

        /// <summary>老程序 xlsx 文件名格式（与明细不同：<c>运行轮次{n}</c> 无下划线）</summary>
        private const string XlsxFileNameFormat = "运行轮次{0}.xlsx";

        /// <summary>
        /// 写入一条老结构明细数据。
        /// </summary>
        /// <param name="targetRoot">目标导出根目录</param>
        /// <param name="archiveName">档案名（空 → 「无档案」）</param>
        /// <param name="stationNumber">工位号</param>
        /// <param name="serialNumber">产品序列号（空 → 时间戳兜底）</param>
        /// <param name="recordTime">测试完成时间（进汇总 CSV）</param>
        /// <param name="payload">持久化载荷</param>
        /// <param name="inputs">数据链输入（用于还原原始曲线）</param>
        /// <param name="adapter">模块适配器（可为 null：则只按 Total 键回退）</param>
        /// <param name="schema">老结构曲线文件规格</param>
        /// <param name="panelPng">整机工位面板图（null → 不生成图像存档与 xlsx 嵌图）</param>
        /// <param name="warnings">非致命问题（已本地化文案，追加写）</param>
        /// <returns>本次写入的运行目录（SN 或 SN(n)）</returns>
        public static string Write(
            string targetRoot,
            string? archiveName,
            int stationNumber,
            string serialNumber,
            DateTime recordTime,
            PersistencePayload payload,
            IReadOnlyDictionary<string, CurveData> inputs,
            ICaseCurveAdapter? adapter,
            CaseCurveFileSchema schema,
            byte[]? panelPng,
            IList<string>? warnings = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(targetRoot);
            ArgumentNullException.ThrowIfNull(payload);
            ArgumentNullException.ThrowIfNull(schema);

            string archive = string.IsNullOrWhiteSpace(archiveName) ? WriterHelpers.NoArchiveFolderName : archiveName.Trim();
            string serial = string.IsNullOrWhiteSpace(serialNumber)
                ? recordTime.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)
                : serialNumber.Trim();

            // 老结构基准目录：{Root}\{档案}\{N}#工位\测试结果（无日期目录）
            string baseDirectory = Path.Combine(
                targetRoot,
                WriterHelpers.SanitizeFileName(archive),
                string.Format(CultureInfo.InvariantCulture, LanguageManager.Instance["TFW_StationSuffix"], stationNumber),
                WriterHelpers.ResultFolderName);
            Directory.CreateDirectory(baseDirectory);

            string directoryName = WriterHelpers.SanitizeFileName(serial);
            string runDirectory = Path.Combine(baseDirectory, TestDataFileWriter.AllocateRunDirectoryName(baseDirectory, directoryName));
            string detailFolder = Path.Combine(runDirectory, schema.FolderName);
            Directory.CreateDirectory(detailFolder);

            int round = ResolveNextRound(detailFolder, schema.FileNameFormat);
            string detailFileName = string.Format(CultureInfo.InvariantCulture, schema.FileNameFormat, round);
            string detailBaseName = Path.GetFileNameWithoutExtension(detailFileName);

            // ── 产物 1：总曲线明细 ──────────────────────────────
            CurveData? totalCurve = ResolveTotalCurve(inputs, adapter);
            if (totalCurve is { Count: > 0 })
            {
                WriteCurveCsv(Path.Combine(detailFolder, detailFileName), schema, totalCurve);
            }

            // ── 产物 2：原始数据（导入源曲线，重算前） ────────────
            CurveData? originCurve = TryMergeOrigin(inputs, adapter);
            if (originCurve is not { Count: > 0 })
            {
                originCurve = totalCurve;
                warnings?.Add(LanguageManager.Instance["PRV_BatchWarnOriginFallback"]);
            }

            if (originCurve is { Count: > 0 })
            {
                string rawFormat = schema.RawFileNameFormat ?? DeriveRawFileNameFormat(schema.FileNameFormat);
                string rawFileName = string.Format(CultureInfo.InvariantCulture, rawFormat, round);
                WriteCurveCsv(Path.Combine(detailFolder, rawFileName), schema, originCurve);
            }

            // ── 产物 3：图像存档（整机面板复刻图；无图不建目录） ──
            if (panelPng is not null)
            {
                string imageFolder = Path.Combine(runDirectory, WriterHelpers.ImagesFolderName);
                Directory.CreateDirectory(imageFolder);
                FileIo.WriteAllBytes(Path.Combine(imageFolder, detailBaseName + ".png"), panelPng);
            }

            // ── 产物 4：数据图片合成 xlsx（老程序版式：A:C 单序列一列到底 + G:L 测试项 + 嵌面板图） ──
            string xlsxName = string.Format(CultureInfo.InvariantCulture, XlsxFileNameFormat, round);
            LegacyCompositeExcelWriter.WriteAt(
                Path.Combine(runDirectory, WriterHelpers.XlsxFolderName, xlsxName),
                Path.GetFileNameWithoutExtension(xlsxName),
                payload,
                totalCurve,
                schema,
                panelPng);

            // ── 产物 5：汇总 CSV（老程序列布局：测试轮次 + 每项 荷重/角度 双列） ──
            SummaryCsvWriter.AppendSummary(
                runDirectory, Path.GetFileName(runDirectory), serial, payload, recordTime,
                legacyLayout: true, round: round);

            return runDirectory;
        }

        /// <summary>
        /// 计算本轮轮次号：已存在同名格式文件的轮次最大值 + 1，无则 1。
        /// 同一批 5 类产物共用同一个轮次号（老程序亦如此）。
        /// </summary>
        private static int ResolveNextRound(string detailFolder, string fileNameFormat)
        {
            string[] parts = string.Format(CultureInfo.InvariantCulture, fileNameFormat, "\u0000").Split('\u0000');
            if (parts.Length != 2 || !Directory.Exists(detailFolder))
            {
                return 1;
            }

            string prefix = parts[0];
            string suffix = parts[1];
            int maxRound = 0;
            foreach (string file in Directory.EnumerateFiles(detailFolder))
            {
                string name = Path.GetFileName(file);
                if (name.Length <= prefix.Length + suffix.Length
                    || !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
                    || !name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string digits = name[prefix.Length..^suffix.Length];
                if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed))
                {
                    maxRound = Math.Max(maxRound, parsed);
                }
            }

            return maxRound + 1;
        }

        /// <summary>原始数据文件名格式：在扩展名前插入「_原始数据」（模块未显式声明时的老结构约定）</summary>
        private static string DeriveRawFileNameFormat(string fileNameFormat)
        {
            string extension = Path.GetExtension(fileNameFormat);
            return extension.Length == 0
                ? $"{fileNameFormat}_原始数据"
                : $"{fileNameFormat[..^extension.Length]}_原始数据{extension}";
        }

        /// <summary>输出总曲线：优先取 Total 键，其次按段拼回</summary>
        private static CurveData? ResolveTotalCurve(IReadOnlyDictionary<string, CurveData> inputs, ICaseCurveAdapter? adapter)
        {
            if (adapter is not null
                && inputs.TryGetValue(adapter.TotalSourceKey, out CurveData? total)
                && total is { Count: > 0 })
            {
                return total;
            }

            return TryMergeOrigin(inputs, adapter);
        }

        /// <summary>按模块声明顺序把段拼回总曲线（失败返回 null）</summary>
        private static CurveData? TryMergeOrigin(IReadOnlyDictionary<string, CurveData> inputs, ICaseCurveAdapter? adapter)
        {
            if (adapter is not null && adapter.TryMergeInputs(inputs, out CurveData? merged, out _) && merged is { Count: > 0 })
            {
                return merged;
            }

            if (adapter is null)
            {
                // 无适配器：按输入字典顺序拼接（确定性回退，仅用于「段键之外没有 Total」的场景）
                return CurveSegmenter.Concat([.. inputs.OrderBy(pair => pair.Key, StringComparer.Ordinal).Select(pair => pair.Value)]);
            }

            return null;
        }

        /// <summary>
        /// 第 i 点的时间（ms）：优先用曲线自带的采集时间轴（老程序存盘曲线不等间隔，实测 206/210/214/216 …），
        /// 没有时间轴才回退到名义步长（老结构 CSV 与 xlsx 必须共用本方法，否则两份产物对不上）。
        /// </summary>
        internal static double ResolveTimeMs(CurveData curve, int index)
        {
            return curve.Time is { } time ? time[index] : index * SampleIntervalMs;
        }

        /// <summary>写老结构三列曲线 CSV（时间/X/Y，数值 3 位小数）</summary>
        private static void WriteCurveCsv(string filePath, CaseCurveFileSchema schema, CurveData curve)
        {
            FileIo.WriteStream(filePath, stream =>
            {
                using StreamWriter writer = new(stream, WriterHelpers.Utf8NoBom);
                writer.WriteLine(WriterHelpers.BuildCsvLine([schema.TimeColumnHeader, schema.XColumnHeader, schema.YColumnHeader]));
                for (int i = 0; i < curve.Count; i++)
                {
                    writer.WriteLine(WriterHelpers.BuildCsvLine(
                    [
                        FormatRound3(ResolveTimeMs(curve, i)),
                        FormatRound3(curve.X[i]),
                        FormatRound3(curve.Y[i])
                    ]));
                }
            });
        }

        private static string FormatRound3(double value)
        {
            return WriterHelpers.FormatDouble(Math.Round(value, 3));
        }
    }
}
