using System.Globalization;
using System.Text;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Correction
{
    /// <summary>
    /// 曲线校正 CSV 文件读取（静态）。
    /// 对齐系统导出格式（TestDataFileWriter.WriteCurveCsv，UTF-8 无 BOM），
    /// 同时兼容老 Excel 另存的「文本（制表符分隔）」形态（Excel 打开 CSV 再另存即为此格式）：
    /// 分隔符按行探测（制表符 → 逗号 → 分号），字段可被双引号包裹；
    /// 表头 Time,X,Y 可缺省；数据行 3 列取第 2、3 列为 X、Y，第 1 列能解析时作为采集时间轴保留；
    /// 2 列直接取 X、Y；空行与无法解析的行跳过。
    /// 编码无需识别：文件按 UTF-8 宽松解码（非法字节换 U+FFFD），GBK 表头解成替换字符后
    /// 只是「非数字行」被跳过，数值列都是 ASCII 不受影响。
    /// </summary>
    internal static class CurveFileReader
    {
        /// <summary>候选列分隔符（按优先级）：制表符（老 Excel 文本格式）→ 逗号（系统导出）→ 分号（部分区域设置）</summary>
        private static readonly char[] ColumnSeparators = ['\t', ',', ';'];

        /// <summary>
        /// 读取曲线 CSV 文件。
        /// </summary>
        /// <param name="path">文件路径</param>
        /// <param name="curve">读取的曲线；失败时为 null</param>
        /// <param name="error">失败原因；成功时为 null</param>
        /// <returns>是否读取成功</returns>
        public static bool TryRead(string path, out CurveData? curve, out string? error)
        {
            curve = null;
            error = null;

            if (string.IsNullOrWhiteSpace(path))
            {
                error = "文件路径为空";
                return false;
            }

            if (!File.Exists(path))
            {
                error = $"文件不存在：{path}";
                return false;
            }

            List<double> xs = [];
            List<double> ys = [];
            // 时间列：老程序存盘曲线（时间,X,Y）带真实采集时间（不等间隔）；
            // 任一行解析不出（新结构导出的 Time 是空白）就整体放弃，宁可没有也不编造
            List<double>? times = [];
            // 行解析缓冲：曲线文件动辄上万行，逐行重建集合纯属浪费
            List<string> fields = [];
            StringBuilder fieldBuffer = new();
            try
            {
                foreach (string rawLine in File.ReadLines(path))
                {
                    // 只裁行尾空白：行首的空时间列（"\t1.5\t10.5"）是有意义的空字段，Trim 掉会让后面各列左移
                    string line = rawLine.TrimEnd();
                    if (line.Length == 0)
                    {
                        continue;
                    }

                    SplitFields(line, DetectSeparator(line), fields, fieldBuffer);
                    // 行尾多余分隔符（如 "0\t1.2\t"）只产生空字段，先裁掉再判列数，否则两列数据会被当成三列取错列
                    int count = TrimTrailingEmpty(fields);

                    // 3 列（Time,X,Y）取 X/Y（并尽量保留时间）；2 列（X,Y）直接取；其他列数（含表头）跳过
                    if (count >= 3)
                    {
                        if (TryParseField(fields[1], out double x) && TryParseField(fields[2], out double y))
                        {
                            xs.Add(x);
                            ys.Add(y);
                            if (times is not null)
                            {
                                if (TryParseField(fields[0], out double timeMs))
                                {
                                    times.Add(timeMs);
                                }
                                else
                                {
                                    times = null;
                                }
                            }
                        }
                    }
                    else if (count == 2)
                    {
                        if (TryParseField(fields[0], out double x) && TryParseField(fields[1], out double y))
                        {
                            xs.Add(x);
                            ys.Add(y);
                            times = null;
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                error = $"文件读取失败：{ex.Message}";
                return false;
            }

            if (xs.Count == 0)
            {
                error = "文件无有效数据行";
                return false;
            }

            double[]? time = times is { Count: > 0 } && times.Count == xs.Count ? [.. times] : null;
            curve = new CurveData([.. xs], [.. ys], time);
            return true;
        }

        /// <summary>
        /// 行级分隔符探测：老 Excel 另存的制表符文件整行用制表符，系统导出的 CSV 用逗号。
        /// 按行（而非整文件）探测，以容忍手工另存后表头与数据行分隔符不一致的文件。
        /// </summary>
        private static char DetectSeparator(string line)
        {
            foreach (char separator in ColumnSeparators)
            {
                if (line.Contains(separator))
                {
                    return separator;
                }
            }

            // 不含任何分隔符的单列行：按逗号拆也只有 1 列，会被列数判定跳掉
            return ColumnSeparators[1];
        }

        /// <summary>
        /// 按分隔符拆字段：剥掉包裹的双引号（"" 视为转义）、字段两端空白去掉。
        /// Excel 只在必要时加引号，但真的加上了不能让引号混进数值解析。
        /// </summary>
        private static void SplitFields(string line, char separator, List<string> fields, StringBuilder buffer)
        {
            fields.Clear();
            buffer.Clear();
            bool inQuotes = false;
            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];
                if (c == '"')
                {
                    if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                    {
                        buffer.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = !inQuotes;
                    }

                    continue;
                }

                if (!inQuotes && c == separator)
                {
                    fields.Add(buffer.ToString().Trim());
                    buffer.Clear();
                    continue;
                }

                buffer.Append(c);
            }

            fields.Add(buffer.ToString().Trim());
        }

        /// <summary>
        /// 裁掉行尾空字段（行尾多余分隔符造成），返回真实列数。
        /// 中间空字段必须保留：三列格式的时间列本来就可能为空。
        /// </summary>
        private static int TrimTrailingEmpty(List<string> fields)
        {
            int count = fields.Count;
            while (count > 0 && fields[count - 1].Length == 0)
            {
                count--;
            }

            return count;
        }

        private static bool TryParseField(string field, out double value)
        {
            return double.TryParse(field, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }
    }
}
