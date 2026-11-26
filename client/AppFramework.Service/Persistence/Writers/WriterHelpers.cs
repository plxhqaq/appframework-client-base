using System.Globalization;
using System.Text;
using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Service.Persistence.Writers
{
    /// <summary>
    /// 内置写入器共享的工具方法（CSV 格式化、文件名清洗、本地化目录名等）。
    /// </summary>
    internal static class WriterHelpers
    {
        // ── 本地化目录/文件名 ──────────────────────────────────────────

        public static string NoArchiveFolderName => LanguageManager.Instance["TFW_NoArchiveFolder"];
        public static string ResultFolderName => LanguageManager.Instance["TFW_ResultFolder"];
        public static string CurveFolderName => LanguageManager.Instance["TFW_CurveFolder"];
        public static string PointsFolderName => LanguageManager.Instance["TFW_PointsFolder"];
        public static string ValuesFolderName => LanguageManager.Instance["TFW_ValuesFolder"];
        public static string DetailsFolderName => LanguageManager.Instance["TFW_DetailsFolder"];
        public static string ImagesFolderName => LanguageManager.Instance["TFW_ImagesFolder"];
        public static string ChartImageName => LanguageManager.Instance["TFW_ChartImage"];
        public static string PanelImageName => LanguageManager.Instance["TFW_PanelImage"];
        public static string SummarySuffix => LanguageManager.Instance["TFW_SummarySuffix"];
        public static string XlsxFolderName => LanguageManager.Instance["TFW_XlsxFolder"];

        /// <summary>无 BOM 的 UTF-8 编码（CSV 同编码写入与追加）</summary>
        public static readonly UTF8Encoding Utf8NoBom = new(false);

        // ── 数值格式化 ────────────────────────────────────────────────

        /// <summary>数值格式化（InvariantCulture，避免区域小数点差异破坏 CSV）</summary>
        public static string FormatDouble(double value)
        {
            return value.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>可空数值格式化（空 → 空字符串）</summary>
        public static string FormatDouble(double? value)
        {
            return value.HasValue ? FormatDouble(value.Value) : string.Empty;
        }

        // ── 判定/描述 ────────────────────────────────────────────────

        /// <summary>
        /// 判定结果文案：已判定 → OK/NG；未判定 → "N/A"（与主页恒显口径一致，与语言无关）
        /// </summary>
        public static string DescribeJudgeResult(TestItemResult item)
        {
            if (!item.IsJudged)
            {
                return "N/A";
            }
            return item.IsOk ? "OK" : "NG";
        }

        /// <summary>
        /// 老结构产物的判定文案：老程序没有 N/A 语义，<b>未判定项一律按 NG</b>。
        /// <para>
        /// 注意不能直接用 <c>IsOk</c>：未判定项的 <c>IsOk</c> 恒为 true（判定未参与），
        /// 必须先判 <c>IsJudged</c>，否则「未判定」会被写成 OK。
        /// </para>
        /// </summary>
        public static string DescribeLegacyJudgeResult(TestItemResult item)
        {
            if (!item.IsJudged)
            {
                return "NG";
            }
            return item.IsOk ? "OK" : "NG";
        }

        /// <summary>
        /// 测试项条目在数值数据文件中的值描述：优先判定值，其次字符串值
        /// </summary>
        public static string DescribeTestItemValue(TestItemResult item)
        {
            if (item.Value.HasValue)
            {
                return FormatDouble(item.Value.Value);
            }
            return item.StringValue ?? string.Empty;
        }

        // ── 文件名工具 ────────────────────────────────────────────────

        /// <summary>清洗文件名非法字符（空名兜底「未命名」）</summary>
        public static string SanitizeFileName(string name)
        {
            string cleaned = name.Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                cleaned = cleaned.Replace(invalid, '_');
            }
            return cleaned.Length == 0 ? "未命名" : cleaned;
        }

        /// <summary>
        /// 同类型目录内条目名去重：重名时依次追加 (1)、(2)…（Windows 文件系统不区分大小写）
        /// </summary>
        public static string ResolveUniqueName(HashSet<string> usedNames, string sourceName)
        {
            string baseName = SanitizeFileName(string.IsNullOrWhiteSpace(sourceName) ? "未命名" : sourceName);
            string candidate = baseName;
            int index = 1;
            while (!usedNames.Add(candidate))
            {
                candidate = $"{baseName}({index++})";
            }
            return candidate;
        }

        // ── CSV 工具 ──────────────────────────────────────────────────

        /// <summary>
        /// CSV 字段转义：统一加双引号并转义内部引号（与历史查询导出写法一致）
        /// </summary>
        public static string CsvField(string? value)
        {
            return $"\"{(value ?? string.Empty).Replace("\"", "\"\"")}\"";
        }

        /// <summary>组装一行 CSV</summary>
        public static string BuildCsvLine(IEnumerable<string?> values)
        {
            return string.Join(",", values.Select(CsvField));
        }

        /// <summary>
        /// 解析一行 CSV（支持引号包裹与引号转义；本类写入的文件均可回读）
        /// </summary>
        public static List<string> ParseCsvLine(string line)
        {
            List<string> fields = [];
            StringBuilder current = new();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (inQuotes)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                        {
                            current.Append('"');
                            i++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(c);
                    }
                }
                else if (c == '"')
                {
                    inQuotes = true;
                }
                else if (c == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(c);
                }
            }
            fields.Add(current.ToString());
            return fields;
        }
    }
}
