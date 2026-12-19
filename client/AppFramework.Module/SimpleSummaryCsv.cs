using System.Globalization;
using System.Text;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Module
{
    /// <summary>
    /// 简单测试项分层汇总 CSV：一次测试一行，按日期/总汇总与工位/档案组合生成四层汇总表。
    /// 供单值判定类模块在自定义存盘与历史导出中共用；实时存盘时按根目录追加并合并新增列。
    /// </summary>
    public static class SimpleSummaryCsv
    {
        private static readonly object SummaryLock = new();
        private static readonly string[] BaseHeaders =
        [
            "完成时间", "产品序列号", "测试工位", "档案", "测试总结果"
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

                // 1) 按日期 + 工位：{档案}/汇总/按日期/{yyyy-MM-dd}/{N}#工位_日汇总.csv
                foreach (IGrouping<(string Archive, DateTime Date, string Station), ModuleSummaryRecord> group in records
                    .GroupBy(r => (NormalizeArchive(r.ArchiveName), r.RecordTime.Date, NormalizeStation(r.StationNumber))))
                {
                    string relativePath = Path.Combine(
                        SanitizeSegment(group.Key.Archive, "无档案"),
                        "汇总", "按日期",
                        group.Key.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                        $"{SanitizeSegment(group.Key.Station, "0#工位")}_日汇总.csv");
                    files.Add(BuildSummaryFile(context, relativePath, group));
                }

                // 2) 按日期总汇总：{档案}/汇总/按日期/{yyyy-MM-dd}/{yyyy-MM-dd}_总汇总.csv
                foreach (IGrouping<(string Archive, DateTime Date), ModuleSummaryRecord> group in records
                    .GroupBy(r => (NormalizeArchive(r.ArchiveName), r.RecordTime.Date)))
                {
                    string date = group.Key.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    string relativePath = Path.Combine(
                        SanitizeSegment(group.Key.Archive, "无档案"),
                        "汇总", "按日期", date,
                        $"{date}_总汇总.csv");
                    files.Add(BuildSummaryFile(context, relativePath, group));
                }

                // 3) 按工位总汇总：{档案}/汇总/总汇总/{N}#工位_总汇总.csv
                foreach (IGrouping<(string Archive, string Station), ModuleSummaryRecord> group in records
                    .GroupBy(r => (NormalizeArchive(r.ArchiveName), NormalizeStation(r.StationNumber))))
                {
                    string relativePath = Path.Combine(
                        SanitizeSegment(group.Key.Archive, "无档案"),
                        "汇总", "总汇总",
                        $"{SanitizeSegment(group.Key.Station, "0#工位")}_总汇总.csv");
                    files.Add(BuildSummaryFile(context, relativePath, group));
                }

                // 4) 档案总汇总：{档案}/汇总/总汇总/{档案}_总汇总.csv
                foreach (IGrouping<string, ModuleSummaryRecord> group in records
                    .GroupBy(r => NormalizeArchive(r.ArchiveName)))
                {
                    string archive = SanitizeSegment(group.Key, "无档案");
                    string relativePath = Path.Combine(
                        archive,
                        "汇总", "总汇总",
                        $"{archive}_总汇总.csv");
                    files.Add(BuildSummaryFile(context, relativePath, group));
                }

                return files;
            }
        }

        private static FileContentItem BuildSummaryFile(
            ModuleSummaryContext context,
            string relativePath,
            IEnumerable<ModuleSummaryRecord> records)
        {
            List<(List<string> Headers, Dictionary<string, string> Values)> newRows =
                [.. records.Select(BuildRow)];

            List<string> newColumns = [];
            foreach ((List<string> headers, _) in newRows)
            {
                foreach (string header in headers)
                {
                    if (!newColumns.Contains(header))
                    {
                        newColumns.Add(header);
                    }
                }
            }

            string fullPath = Path.Combine(context.RootPath, relativePath);
            if (!context.AppendExisting || !File.Exists(fullPath))
            {
                List<string> headers = MergeHeaders(newColumns, []);
                List<List<string>> rows =
                [
                    .. newRows.Select(row => headers.Select(header => row.Values.GetValueOrDefault(header, string.Empty)).ToList())
                ];
                return new FileContentItem(relativePath, Serialize(headers, rows));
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
                List<string> headers = MergeHeaders(newColumns, []);
                List<List<string>> rows =
                [
                    .. newRows.Select(row => headers.Select(header => row.Values.GetValueOrDefault(header, string.Empty)).ToList())
                ];
                return new FileContentItem(relativePath, Serialize(headers, rows));
            }

            List<string> mergedHeaders = MergeHeaders(existingHeaders, newColumns);
            List<List<string>> mergedRows = [];
            foreach (List<string> row in existingRows)
            {
                mergedRows.Add(mergedHeaders.Select(header =>
                {
                    int index = existingHeaders.IndexOf(header);
                    if (index >= 0 && index < row.Count)
                    {
                        return row[index];
                    }
                    return string.Empty;
                }).ToList());
            }
            foreach ((_, Dictionary<string, string> values) in newRows)
            {
                mergedRows.Add(mergedHeaders.Select(header => values.GetValueOrDefault(header, string.Empty)).ToList());
            }

            return new FileContentItem(relativePath, Serialize(mergedHeaders, mergedRows));
        }

        private static (List<string> Headers, Dictionary<string, string> Values) BuildRow(ModuleSummaryRecord record)
        {
            List<string> headers = [.. BaseHeaders];
            Dictionary<string, string> values = new(StringComparer.Ordinal)
            {
                ["完成时间"] = record.RecordTime.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                ["产品序列号"] = record.SerialNumber ?? string.Empty,
                ["测试工位"] = NormalizeStation(record.StationNumber),
                ["档案"] = record.ArchiveName ?? string.Empty,
                ["测试总结果"] = record.OverallOk ? "OK" : "NG",
            };

            foreach (TestItemResult item in record.Payload?.ItemResults ?? [])
            {
                string name = string.IsNullOrWhiteSpace(item.ItemName) ? "项目" : item.ItemName;
                AddColumn(headers, values, $"{name}_实测值", Number(item.Value));
                AddColumn(headers, values, $"{name}_单位", item.Unit ?? string.Empty);
                AddColumn(headers, values, $"{name}_下限", Number(item.MinValue));
                AddColumn(headers, values, $"{name}_上限", Number(item.MaxValue));
                AddColumn(headers, values, $"{name}_结果", DescribeResult(item));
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

        private static List<string> MergeHeaders(List<string> existing, List<string> added)
        {
            List<string> merged = [.. existing];
            foreach (string header in added)
            {
                if (!merged.Contains(header))
                {
                    merged.Add(header);
                }
            }
            return merged;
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
