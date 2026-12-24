using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Core.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence.Writers
{
    /// <summary>
    /// 汇总 CSV 写入器。
    /// 单轮汇总（{序号目录}_汇总数据.csv）+ 滚动汇总（工位日汇总 + 每日总汇总）。
    /// </summary>
    internal static class SummaryCsvWriter
    {
        /// <summary>
        /// 向 {目录名}_汇总数据.csv 追加一行。
        /// <para>新结构（默认）：[完成时间,产品序列号,测试总等级,测试总结果, {各项}_数值|{各项}_X,{各项}_Y,{各项}_等级,{各项}_结果…]。</para>
        /// <para>老结构（<paramref name="legacyLayout"/>）：[完成时间,产品序列号,测试轮次,测试总等级,测试总结果,
        /// {项}荷重[{计算值}],{项}角度[{计算值}],{项}等级,{项}结果…]。老程序按「角度/荷重」双列存每个测试项，
        /// 新程序内部只有标注点 X/Y，若只导出单轴就无法与老程序逐列对账。</para>
        /// 文件已存在则追加；新行引入新列时按「旧列+新列」并集重写整个文件（旧行缺失列补空）。
        /// </summary>
        /// <param name="runDirectory">运行目录</param>
        /// <param name="directoryName">汇总文件名前缀（通常为目录名）</param>
        /// <param name="serialNumber">产品序列号</param>
        /// <param name="payload">持久化载荷</param>
        /// <param name="recordTime">测试完成时间</param>
        /// <param name="legacyLayout">是否按老程序列布局（含「测试轮次」与荷重/角度双列）</param>
        /// <param name="round">轮次号（仅老结构用）</param>
        public static void AppendSummary(
            string runDirectory,
            string directoryName,
            string serialNumber,
            PersistencePayload payload,
            DateTime recordTime,
            bool legacyLayout = false,
            int? round = null)
        {
            (List<string> newHeaders, Dictionary<string, string> values) = BuildSummaryHeadersAndValues(
                payload, serialNumber, recordTime, "yyyy-MM-dd HH:mm:ss.fff", legacyLayout, round);

            string filePath = Path.Combine(runDirectory, $"{directoryName}{WriterHelpers.SummarySuffix}");

            FileIo.Execute(() =>
            {
                List<string> existingHeaders = [];
                List<List<string>> existingRows = [];
                if (FileIo.Exists(filePath))
                {
                    foreach (string line in FileIo.ReadAllLines(filePath))
                    {
                        if (string.IsNullOrWhiteSpace(line))
                        {
                            continue;
                        }
                        List<string> fields = WriterHelpers.ParseCsvLine(line);
                        if (existingHeaders.Count == 0)
                        {
                            existingHeaders = fields;
                        }
                        else
                        {
                            existingRows.Add(fields);
                        }
                    }
                }

                if (existingHeaders.Count == 0)
                {
                    // 新文件：写表头与首行
                    FileIo.WriteStream(filePath, stream =>
                    {
                        using StreamWriter writer = new(stream, WriterHelpers.Utf8NoBom);
                        writer.WriteLine(WriterHelpers.BuildCsvLine(newHeaders));
                        writer.WriteLine(WriterHelpers.BuildCsvLine(newHeaders.Select(header => values.GetValueOrDefault(header, string.Empty))));
                    });
                    return;
                }

                bool hasNewColumn = newHeaders.Any(header => !existingHeaders.Contains(header));
                if (hasNewColumn)
                {
                    // 列集变化：按并集重写，旧行缺失的列补空
                    List<string> mergedHeaders = [.. existingHeaders];
                    foreach (string header in newHeaders)
                    {
                        if (!mergedHeaders.Contains(header))
                        {
                            mergedHeaders.Add(header);
                        }
                    }

                    FileIo.WriteStream(filePath, stream =>
                    {
                        using StreamWriter writer = new(stream, WriterHelpers.Utf8NoBom);
                        writer.WriteLine(WriterHelpers.BuildCsvLine(mergedHeaders));
                        foreach (List<string> row in existingRows)
                        {
                            writer.WriteLine(WriterHelpers.BuildCsvLine(mergedHeaders.Select(header =>
                            {
                                int index = existingHeaders.IndexOf(header);
                                return index >= 0 && index < row.Count ? row[index] : string.Empty;
                            })));
                        }
                        writer.WriteLine(WriterHelpers.BuildCsvLine(mergedHeaders.Select(header => values.GetValueOrDefault(header, string.Empty))));
                    });
                    return;
                }

                // 同列集：直接追加
                FileIo.AppendAllText(filePath, WriterHelpers.BuildCsvLine(existingHeaders.Select(header => values.GetValueOrDefault(header, string.Empty))) + Environment.NewLine);
            });
        }

        /// <summary>
        /// 追加两份滚动汇总（静态锁保护多工位并发）：
        /// 工位日汇总 {dd}\{N}#工位\{N}#工位_汇总.csv；每日总汇总 {dd}\{yyyy-MM-dd}_汇总.csv（完成时间后含「测试工位」列）。
        /// 行时间格式 yyyy-MM-dd_HH:mm:ss.fff；表头变更时旧文件改名归档后新建。
        /// </summary>
        public static void AppendRollingSummaries(TestRunFileContext context, string archive, string serialNumber, PersistencePayload payload)
        {
            DateTime recordTime = context.RecordTime;
            string dateFolder = Path.Combine(
                context.RootPath,
                WriterHelpers.SanitizeFileName(archive),
                recordTime.ToString("yyyy", CultureInfo.InvariantCulture),
                recordTime.ToString("MM", CultureInfo.InvariantCulture),
                recordTime.ToString("dd", CultureInfo.InvariantCulture));
            string stationName = string.Format(LanguageManager.Instance["TFW_StationSuffix"], context.StationNumber);

            string stationSummaryPath = Path.Combine(
                dateFolder,
                stationName,
                string.Format(LanguageManager.Instance["TFW_RollingStationSummary"], context.StationNumber));
            string dailySummaryPath = Path.Combine(
                dateFolder,
                string.Format(LanguageManager.Instance["TFW_RollingDailySummary"], recordTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)));

            (List<string> headers, Dictionary<string, string> values) = BuildSummaryHeadersAndValues(
                payload, serialNumber, recordTime, "yyyy-MM-dd_HH:mm:ss.fff");

            // 每日总汇总：完成时间后插入「测试工位」列
            List<string> dailyHeaders = [.. headers];
            dailyHeaders.Insert(1, "测试工位");
            Dictionary<string, string> dailyValues = new(values)
            {
                ["测试工位"] = stationName
            };

            FileIo.Execute(() =>
            {
                AppendRollingSummary(stationSummaryPath, headers, values);
                AppendRollingSummary(dailySummaryPath, dailyHeaders, dailyValues);
            });
        }

        /// <summary>
        /// 构建汇总表头与行值（工位滚动汇总与单轮汇总同构；每日汇总由调用方插入「测试工位」列）。
        /// 列：完成时间,产品序列号,[测试轮次,]测试总等级,测试总结果, {各项}_数值|{各项}_X,{各项}_Y,{各项}_等级,{各项}_结果…
        /// </summary>
        private static (List<string> Headers, Dictionary<string, string> Values) BuildSummaryHeadersAndValues(
            PersistencePayload payload, string serialNumber, DateTime recordTime, string timeFormat,
            bool legacyLayout = false, int? round = null)
        {
            List<string> headers = ["完成时间", "产品序列号"];
            Dictionary<string, string> values = new()
            {
                ["完成时间"] = recordTime.ToString(timeFormat, CultureInfo.InvariantCulture),
                ["产品序列号"] = serialNumber
            };

            if (legacyLayout)
            {
                // 老程序列序：测试轮次紧跟产品序列号
                headers.Add("测试轮次");
                values["测试轮次"] = round?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;
            }

            headers.Add("测试总等级");
            headers.Add("测试总结果");
            values["测试总等级"] = payload.OverallLevel ?? string.Empty;
            values["测试总结果"] = payload.OverallOk ? "OK" : "NG";

            foreach (TestItemResult item in payload.ItemResults)
            {
                if (legacyLayout)
                {
                    AppendLegacyItemColumns(headers, values, item);
                    continue;
                }

                if (item.Marker is { } marker)
                {
                    // 点类型（拐点/区间查找等）按两轴导出：Marker 始终含 X/Y，
                    // XValue/YValue 仅保留输出轴选中的那一轴，缺失时回填 Marker 对应轴。
                    headers.Add($"{item.ItemName}_X");
                    headers.Add($"{item.ItemName}_Y");
                    headers.Add($"{item.ItemName}_等级");
                    headers.Add($"{item.ItemName}_结果");
                    values[$"{item.ItemName}_X"] = WriterHelpers.FormatDouble(item.XValue ?? marker.X);
                    values[$"{item.ItemName}_Y"] = WriterHelpers.FormatDouble(item.YValue ?? marker.Y);
                }
                else
                {
                    headers.Add($"{item.ItemName}_数值");
                    headers.Add($"{item.ItemName}_等级");
                    headers.Add($"{item.ItemName}_结果");
                    values[$"{item.ItemName}_数值"] = item.Value.HasValue ? WriterHelpers.FormatDouble(item.Value.Value) : item.StringValue ?? string.Empty;
                }
                values[$"{item.ItemName}_等级"] = item.Level ?? string.Empty;
                values[$"{item.ItemName}_结果"] = WriterHelpers.DescribeJudgeResult(item);
            }
            return (headers, values);
        }

        /// <summary>
        /// 老程序单测试项 4 列：{名}荷重[{计算值}], {名}角度[{计算值}], {名}等级, {名}结果。
        /// 荷重取标注点 Y、角度取标注点 X（新程序 Marker.X/Y 与老程序「角度/荷重」同义）；
        /// 纯值项（无标注点）两列同填补偿值——老程序计算项的角度计算值也是回填荷重计算值。
        /// </summary>
        private static void AppendLegacyItemColumns(
            List<string> headers, Dictionary<string, string> values, TestItemResult item)
        {
            string suffix = item.IsCalculatedItem ? "计算值" : string.Empty;
            string loadHeader = $"{item.ItemName}荷重{suffix}";
            string angleHeader = $"{item.ItemName}角度{suffix}";
            string levelHeader = $"{item.ItemName}等级";
            string resultHeader = $"{item.ItemName}结果";

            headers.Add(loadHeader);
            headers.Add(angleHeader);
            headers.Add(levelHeader);
            headers.Add(resultHeader);
            values[loadHeader] = FormatLegacyAxisValue(LegacyAxisValues.Load(item), item);
            values[angleHeader] = FormatLegacyAxisValue(LegacyAxisValues.Angle(item), item);
            values[levelHeader] = item.Level ?? string.Empty;
            // 老结构无 N/A 语义：未判定项一律 NG（新布局的 {名}_结果 仍走 DescribeJudgeResult）
            values[resultHeader] = WriterHelpers.DescribeLegacyJudgeResult(item);
        }

        /// <summary>老结构数值列取值：优先指定轴（标注点），无标注点时用补偿值（纯值项两轴同值），字符串项落原文。</summary>
        private static string FormatLegacyAxisValue(double? axisValue, TestItemResult item)
        {
            if (axisValue.HasValue)
            {
                return WriterHelpers.FormatDouble(axisValue.Value);
            }

            return item.Value.HasValue
                ? WriterHelpers.FormatDouble(item.Value.Value)
                : item.StringValue ?? string.Empty;
        }

        /// <summary>
        /// 写入/追加一份滚动汇总：无文件→新建；表头一致→追加一行；表头变更→旧文件改名归档（_{HHmmssfff}，重名加序号）后新建
        /// </summary>
        private static void AppendRollingSummary(string filePath, List<string> headers, Dictionary<string, string> values)
        {
            FileIo.CreateDirectory(Path.GetDirectoryName(filePath)!);

            if (FileIo.Exists(filePath))
            {
                List<string>? existingHeaders = ReadCsvHeaders(filePath);
                if (existingHeaders is not null && existingHeaders.SequenceEqual(headers))
                {
                    FileIo.AppendAllText(filePath, WriterHelpers.BuildCsvLine(headers.Select(header => values.GetValueOrDefault(header, string.Empty))) + Environment.NewLine);
                    return;
                }

                // 表头变更：原文件改名归档后新建（保留旧结构数据）
                FileIo.Move(filePath, AllocateArchivedSummaryPath(filePath));
            }

            FileIo.WriteStream(filePath, stream =>
            {
                using StreamWriter writer = new(stream, WriterHelpers.Utf8NoBom);
                writer.WriteLine(WriterHelpers.BuildCsvLine(headers));
                writer.WriteLine(WriterHelpers.BuildCsvLine(headers.Select(header => values.GetValueOrDefault(header, string.Empty))));
            });
        }

        /// <summary>读取 CSV 首个非空行表头（空文件返回 null）</summary>
        private static List<string>? ReadCsvHeaders(string filePath)
        {
            foreach (string line in FileIo.ReadAllLines(filePath))
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    return WriterHelpers.ParseCsvLine(line);
                }
            }
            return null;
        }

        /// <summary>
        /// 生成归档文件路径：{原文件名}_{HHmmssfff}{扩展名}（重名时依次追加 (1)(2)…）
        /// </summary>
        private static string AllocateArchivedSummaryPath(string filePath)
        {
            string directory = Path.GetDirectoryName(filePath) ?? string.Empty;
            string name = Path.GetFileNameWithoutExtension(filePath);
            string extension = Path.GetExtension(filePath);
            string stamp = DateTime.Now.ToString("HHmmssfff", CultureInfo.InvariantCulture);

            string candidate = Path.Combine(directory, $"{name}_{stamp}{extension}");
            int index = 1;
            while (FileIo.Exists(candidate))
            {
                candidate = Path.Combine(directory, $"{name}_{stamp}({index++}){extension}");
            }
            return candidate;
        }
    }
}
