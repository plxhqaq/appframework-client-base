using AppFramework.Core.Internationalization;
using AppFramework.Core.IO;

namespace AppFramework.Service.Persistence.Writers
{
    /// <summary>
    /// 数值数据 CSV 写入器。
    /// 在 {runDirectory}\{数值数据目录} 下写入数值/字符串/测试项条目的汇总表。
    /// </summary>
    internal static class ValueDataFileWriter
    {
        /// <summary>
        /// 写入数值数据 CSV。
        /// </summary>
        /// <param name="runDirectory">本轮测试的序号目录路径</param>
        /// <param name="valueRows">已收集的数值行（条目名, 类型, 值）</param>
        public static void Write(string runDirectory, IReadOnlyList<(string Name, string Type, string Value)> valueRows)
        {
            if (valueRows.Count == 0)
            {
                return;
            }

            string folder = Path.Combine(runDirectory, WriterHelpers.ValuesFolderName);
            FileIo.WriteStream(Path.Combine(folder, WriterHelpers.ValuesFolderName + ".csv"), stream =>
            {
                using StreamWriter writer = new(stream, WriterHelpers.Utf8NoBom);
                writer.WriteLine(WriterHelpers.BuildCsvLine(["条目名", "类型", "值"]));
                foreach ((string name, string type, string value) in valueRows)
                {
                    writer.WriteLine(WriterHelpers.BuildCsvLine([name, type, value]));
                }
            });
        }

        /// <summary>
        /// 从持久化条目中收集数值行（供协调器在遍历时调用）。
        /// </summary>
        public static List<(string Name, string Type, string Value)> CollectValueRows(
            IEnumerable<Data.Processing.Models.PersistenceEntry> entries)
        {
            List<(string Name, string Type, string Value)> rows = [];

            foreach (var entry in entries)
            {
                switch (entry.Kind)
                {
                    case Data.Processing.Models.DataKind.Value when entry.Value.HasValue:
                        rows.Add((entry.SourceName, LanguageManager.Instance["TFW_ValueKind"], WriterHelpers.FormatDouble(entry.Value.Value)));
                        break;

                    case Data.Processing.Models.DataKind.String when entry.StringValue is not null:
                        rows.Add((entry.SourceName, LanguageManager.Instance["TFW_StringKind"], entry.StringValue));
                        break;

                    case Data.Processing.Models.DataKind.TestItem when entry.TestItem is not null:
                        rows.Add((entry.SourceName, LanguageManager.Instance["TFW_TestItemKind"], WriterHelpers.DescribeTestItemValue(entry.TestItem)));
                        break;
                }
            }

            return rows;
        }
    }
}
