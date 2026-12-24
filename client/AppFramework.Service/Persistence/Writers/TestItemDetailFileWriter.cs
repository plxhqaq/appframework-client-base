using AppFramework.Core.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence.Writers
{
    /// <summary>
    /// 详细数据 CSV 写入器。
    /// 在 {runDirectory}\{详细数据目录} 下写入测试项全集（名称/数值/X/Y/等级/结果/是否判定）。
    /// </summary>
    internal static class TestItemDetailFileWriter
    {
        /// <summary>
        /// 写详细数据 CSV（测试项全集）。
        /// </summary>
        public static void Write(string runDirectory, PersistencePayload payload)
        {
            if (payload.ItemResults.Count == 0)
            {
                return;
            }

            string folder = Path.Combine(runDirectory, WriterHelpers.DetailsFolderName);
            FileIo.WriteStream(Path.Combine(folder, WriterHelpers.DetailsFolderName + ".csv"), stream =>
            {
                using StreamWriter writer = new(stream, WriterHelpers.Utf8NoBom);
                writer.WriteLine(WriterHelpers.BuildCsvLine(["名称", "数值", "X", "Y", "等级", "结果", "是否判定"]));
                foreach (TestItemResult item in payload.ItemResults)
                {
                    writer.WriteLine(WriterHelpers.BuildCsvLine(
                    [
                        item.ItemName,
                        item.Value.HasValue ? WriterHelpers.FormatDouble(item.Value.Value) : item.StringValue ?? string.Empty,
                        // 点类型只保留输出轴时，另一轴回填标注点坐标，保证 X/Y 两列都可见
                        WriterHelpers.FormatDouble(item.XValue ?? item.Marker?.X),
                        WriterHelpers.FormatDouble(item.YValue ?? item.Marker?.Y),
                        item.Level ?? string.Empty,
                        WriterHelpers.DescribeJudgeResult(item),
                        item.IsJudged ? "是" : "否"
                    ]));
                }
            });
        }
    }
}
