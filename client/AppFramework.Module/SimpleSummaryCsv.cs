using System.Globalization;
using System.Text;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Module
{
    /// <summary>
    /// 简单测试项汇总 CSV：
    /// 1) 每日汇总：{档案}/{yyyy}/{MM}/{dd}/{yyyy-MM-dd}_日汇总.csv，含通用信息与每个测试项信息；
    ///    表头变化时旧文件加时间后缀改名保留，新建当前表头的汇总文件。
    /// 2) 档案简略汇总：{档案}/{档案}_总汇总.csv，仅含通用信息一行一次测试。
    /// 供单值判定类模块在自定义存盘与历史导出中共用。
    /// </summary>
    public static class SimpleSummaryCsv
    {
        private static readonly object SummaryLock = new();
        private static readonly string[] BaseHeaders =
        [
            "完成时间", "测试时长(秒)", "产品序列号", "测试工位", "档案", "测试总结果"
        ];

        public static IReadOnlyList<FileContentItem> CreateSummaryFiles(ModuleSummaryContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (context.Records.Count == 0)
            {
                return [];
            }

            lock (SummaryLock)
            {
                List<ModuleSummaryRecord> records = [.. context.Records.OrderBy(r => r.RecordTime)];
                List<FileContentItem> files = [];

                // 1) 每日汇总：{档案}/{yyyy}/{MM}/{dd}/{yyyy-MM-dd}_日汇总.csv
                foreach (IGrouping<(string Archive, DateTime Date), ModuleSummaryRecord> group in records
                    .GroupBy(r => (NormalizeArchive(r.ArchiveName), r.RecordTime.Date)))
                {
                    string archive = SanitizeSegment(group.Key.Archive, "无档案");
                    string date = group.Key.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    string relativePath = Path.Combine(
                        archive,
                        group.Key.Date.ToString("yyyy", CultureInfo.InvariantCulture),
                        group.Key.Date.ToString("MM", CultureInfo.InvariantCulture),
                        group.Key.Date.ToString("dd", CultureInfo.InvariantCulture),
                        $"{date}_日汇总.csv");
                    files.Add(BuildDailySummaryFile(context, relativePath, group));
                }

                // 2) 档案简略汇总：{档案}/{档案}_总汇总.csv
                foreach (IGrouping<string, ModuleSummaryRecord> group in records
                    .GroupBy(r => NormalizeArchive(r.ArchiveName)))
                {
                    string archive = SanitizeSegment(group.Key, "无档案");
                    string relativePath = Path.Combine(archive, $"{archive}_总汇总.csv");
                    files.Add(BuildSummaryFile(context, relativePath, group, includeItems: false));
                }

                return files;
            }
        }

        private static FileContentItem BuildDailySummaryFile(
            ModuleSummaryContext context,
            string relativePath,
            IEnumerable<ModuleSummaryRecord> records) =>
            BuildSummaryFile(context, relativePath, records, includeItems: true);

        private static FileContentItem BuildSummaryFile(
            ModuleSummaryContext context,
            string relativePath,
            IEnumerable<ModuleSummaryRecord> records,
            bool includeItems)
        {
            List<(List<string> Headers, Dictionary<string, string> Values)> newRows =
                [.. records.Select(record => BuildRow(record, includeItems))];

            List<string> newHeaders = [.. BaseHeaders];
            foreach ((List<string> headers, _) in newRows)
            {
                foreach (string header in headers)
                {
                    if (!newHeaders.Contains(header))
                    {
                        newHeaders.Add(header);
                    }
                }
            }

            List<List<string>> newSerialized = BuildRows(newHeaders, newRows);
            string fullPath = Path.Combine(context.RootPath, relativePath);
            if (!context.AppendExisting || !File.Exists(fullPath))
            {
                return new FileContentItem(relativePath, Serialize(newHeaders, newSerialized));
            }

            List<string> existingHeaders = [];
            List<List<string>> existingRows = [];
            bool headerRead = false;
            foreach (string line in File.ReadLines(fullPath))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                List<string> fields = ParseCsvLine(line);
                if (!headerRead)
                {
                    existingHeaders = fields;
                    headerRead = true;
                    continue;
                }
                existingRows.Add(fields);
            }

            if (!headerRead || existingHeaders.Count == 0)
            {
                return new FileContentItem(relativePath, Serialize(newHeaders, newSerialized));
            }

            if (!existingHeaders.SequenceEqual(newHeaders, StringComparer.Ordinal))
            {
                ArchiveExistingSummary(fullPath);
                return new FileContentItem(relativePath, Serialize(newHeaders, newSerialized));
            }

            List<List<string>> rows = [.. existingRows, .. newSerialized];
            return new FileContentItem(relativePath, Serialize(newHeaders, rows));
        }

        private static void ArchiveExistingSummary(string fullPath)
        {
            string directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
            string stem = Path.GetFileNameWithoutExtension(fullPath);
            string extension = Path.GetExtension(fullPath);
            string timestamp = DateTime.Now.ToString("HHmmssfff", CultureInfo.InvariantCulture);
            string archived = Path.Combine(directory, $"{stem}_{timestamp}{extension}");
            for (int index = 1; File.Exists(archived); index++)
            {
                archived = Path.Combine(directory, $"{stem}_{timestamp}({index}){extension}");
            }
            File.Move(fullPath, archived);
        }

        private static List<List<string>> BuildRows(
            List<string> headers,
            List<(List<string> Headers, Dictionary<string, string> Values)> rows) =>
            [.. rows.Select(row => headers.Select(header => row.Values.GetValueOrDefault(header, string.Empty)).ToList())];

        private static (List<string> Headers, Dictionary<string, string> Values) BuildRow(
            ModuleSummaryRecord record,
            bool includeItems)
        {
            List<string> headers = [.. BaseHeaders];
            Dictionary<string, string> values = new(StringComparer.Ordinal)
            {
                ["完成时间"] = record.RecordTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                ["测试时长(秒)"] = record.RunTimeSeconds.ToString("0.###", CultureInfo.InvariantCulture),
                ["产品序列号"] = record.SerialNumber ?? string.Empty,
                ["测试工位"] = NormalizeStation(record.StationNumber),
                ["档案"] = record.ArchiveName ?? string.Empty,
                ["测试总结果"] = record.OverallOk ? "OK" : "NG",
            };

            if (includeItems)
            {
                foreach (TestItemResult item in record.Payload?.ItemResults ?? [])
                {
                    string name = string.IsNullOrWhiteSpace(item.ItemName) ? "项目" : item.ItemName;
                    AddColumn(headers, values, $"{name}_测量值", Number(item.Value));
                    AddColumn(headers, values, $"{name}_单位", item.Unit ?? string.Empty);
                    AddColumn(headers, values, $"{name}_下限", Number(item.MinValue));
                    AddColumn(headers, values, $"{name}_上限", Number(item.MaxValue));
                    AddColumn(headers, values, $"{name}_结果", DescribeResult(item));
                }
            }

            return (headers, values);
        }

        private static void AddColumn(
            List<string> headers,
            Dictionary<string, string> values,
            string header,
            string value)
        {
            if (!headers.Contains(header))
            {
                headers.Add(header);
            }
            values[header] = value;
        }

        private static byte[] Serialize(List<string> headers, List<List<string>> rows)
        {
            StringBuilder builder = new();
            builder.Append(Row(headers)).Append("\r\n");
            foreach (List<string> row in rows)
            {
                builder.Append(Row(row)).Append("\r\n");
            }
            return new UTF8Encoding(false).GetBytes(builder.ToString());
        }

        private static string Row(IEnumerable<string> values) => string.Join(",", values.Select(Escape));

        private static string Escape(string value)
        {
            string safe = value ?? string.Empty;
            return safe.IndexOfAny([',', '"', '\r', '\n']) >= 0
                ? "\"" + safe.Replace("\"", "\"\"") + "\""
                : safe;
        }

        private static List<string> ParseCsvLine(string line)
        {
            List<string> fields = [];
            StringBuilder current = new();
            bool inQuotes = false;
            for (int index = 0; index < line.Length; index++)
            {
                char character = line[index];
                if (inQuotes)
                {
                    if (character == '"')
                    {
                        if (index + 1 < line.Length && line[index + 1] == '"')
                        {
                            current.Append('"');
                            index++;
                        }
                        else
                        {
                            inQuotes = false;
                        }
                    }
                    else
                    {
                        current.Append(character);
                    }
                }
                else if (character == '"')
                {
                    inQuotes = true;
                }
                else if (character == ',')
                {
                    fields.Add(current.ToString());
                    current.Clear();
                }
                else
                {
                    current.Append(character);
                }
            }
            fields.Add(current.ToString());
            return fields;
        }

        private static string NormalizeArchive(string? archiveName)
            => string.IsNullOrWhiteSpace(archiveName) ? "无档案" : archiveName.Trim();

        private static string NormalizeStation(string? stationNumber)
        {
            string station = stationNumber?.Trim() ?? string.Empty;
            if (station.Length == 0)
            {
                return string.Empty;
            }
            return station.Contains('#') ? station : $"{station}#工位";
        }

        private static string SanitizeSegment(string value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }
            char[] invalid = Path.GetInvalidFileNameChars();
            string sanitized = string.Concat(value.Select(character => invalid.Contains(character) ? '_' : character))
                .Trim()
                .TrimEnd('.');
            return sanitized.Length == 0 ? fallback : sanitized;
        }

        private static string DescribeResult(TestItemResult item) =>
            !item.IsJudged ? "N/A" : item.IsOk ? "OK" : "NG";

        private static string Number(double? value) =>
            value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
    }
}
