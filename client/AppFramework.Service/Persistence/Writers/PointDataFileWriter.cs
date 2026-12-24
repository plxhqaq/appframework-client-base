using AppFramework.Core.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence.Writers
{
    /// <summary>
    /// 点数据 CSV 写入器。
    /// 在 {runDirectory}\{点数据目录} 下为每组点数据生成一个 CSV（列结构 Time,X,Y）。
    /// </summary>
    internal static class PointDataFileWriter
    {
        /// <summary>
        /// 写入所有点数据条目。
        /// </summary>
        public static void Write(string runDirectory, PersistencePayload payload)
        {
            HashSet<string> pointsNames = new(StringComparer.OrdinalIgnoreCase);

            foreach (PersistenceEntry entry in payload.Entries)
            {
                if (entry.Kind == DataKind.Points && entry.Points is not null)
                {
                    WritePointsCsv(
                        Path.Combine(runDirectory, WriterHelpers.PointsFolderName),
                        WriterHelpers.ResolveUniqueName(pointsNames, entry.SourceName),
                        entry.Points);
                }
            }
        }

        /// <summary>
        /// 写点数据 CSV（列结构 Time,X,Y，时间轴来自 <see cref="CurvePoint.Time"/>）
        /// </summary>
        private static void WritePointsCsv(string folder, string fileName, IReadOnlyList<CurvePoint> points)
        {
            FileIo.WriteStream(Path.Combine(folder, $"{fileName}.csv"), stream =>
            {
                using StreamWriter writer = new(stream, WriterHelpers.Utf8NoBom);
                writer.WriteLine(WriterHelpers.BuildCsvLine(["Time", "X", "Y"]));
                foreach (CurvePoint point in points)
                {
                    writer.WriteLine(WriterHelpers.BuildCsvLine([WriterHelpers.FormatDouble(point.Time), WriterHelpers.FormatDouble(point.X), WriterHelpers.FormatDouble(point.Y)]));
                }
            });
        }
    }
}
