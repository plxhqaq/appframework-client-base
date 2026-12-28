using AppFramework.Core.IO;
using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Models;

namespace AppFramework.Service.Persistence.Writers
{
    /// <summary>
    /// 曲线数据 CSV 写入器。
    /// 在 {runDirectory}\{曲线数据目录} 下为每条曲线生成一个 CSV（列结构 Time,X,Y）。
    /// </summary>
    internal static class CurveDataFileWriter
    {
        /// <summary>
        /// 写入所有曲线数据条目。
        /// </summary>
        public static void Write(string runDirectory, PersistencePayload payload)
        {
            HashSet<string> curveNames = new(StringComparer.OrdinalIgnoreCase);

            foreach (PersistenceEntry entry in payload.Entries)
            {
                if (entry.Kind == DataKind.Curve && entry.Curve is not null)
                {
                    WriteCurveCsv(
                        Path.Combine(runDirectory, WriterHelpers.CurveFolderName),
                        WriterHelpers.ResolveUniqueName(curveNames, entry.SourceName),
                        entry.Curve);
                }
            }
        }

        /// <summary>
        /// 写曲线数据 CSV（列结构 Time,X,Y；CurveData 仅含 X/Y 数组无时间轴，Time 列留空不编造数据）
        /// </summary>
        private static void WriteCurveCsv(string folder, string fileName, CurveData curve)
        {
            FileIo.WriteStream(Path.Combine(folder, $"{fileName}.csv"), stream =>
            {
                using StreamWriter writer = new(stream, WriterHelpers.Utf8NoBom);
                writer.WriteLine(WriterHelpers.BuildCsvLine(["Time", "X", "Y"]));
                for (int i = 0; i < curve.Count; i++)
                {
                    string time = curve.Time is not null && i < curve.Time.Length
                        ? WriterHelpers.FormatDouble(curve.Time[i])
                        : string.Empty;
                    writer.WriteLine(WriterHelpers.BuildCsvLine([time, WriterHelpers.FormatDouble(curve.X[i]), WriterHelpers.FormatDouble(curve.Y[i])]));
                }
            });
        }
    }
}
