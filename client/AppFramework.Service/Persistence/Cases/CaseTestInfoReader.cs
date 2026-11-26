using System.Globalization;
using AppFramework.Core.Internationalization;
using AppFramework.Service.Persistence.Writers;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 从被导入的明细数据中提取测试信息（序列号 / 测试时间 / 工位号 / 档案名）。
    /// <para>
    /// 硬性口径：信息一律以被导入数据为准，<see cref="DateTime.Now"/> 只在完全无法解析时兜底，
    /// 且由调用方在结果项里记一条 warning —— 保证导出结果与源数据一致。
    /// </para>
    /// </summary>
    internal static class CaseTestInfoReader
    {
        /// <summary>汇总 CSV 支持的时间格式（新结构用空格分隔，历史版本用下划线）</summary>
        private static readonly string[] TimeFormats =
        [
            "yyyy-MM-dd HH:mm:ss.fff",
            "yyyy-MM-dd_HH:mm:ss.fff",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd_HH:mm:ss"
        ];

        /// <summary>
        /// 读取一条明细数据的测试信息。
        /// </summary>
        /// <param name="caseDirectory">明细运行目录</param>
        /// <param name="scanRoot">扫描根目录（用于推导日期/工位目录；无档案名时才用它兜底推导档案名）</param>
        /// <param name="archiveFallback">当前数据链所在档案名（非空即以此为准，不从路径截取）</param>
        /// <param name="totalCurveFile">总曲线文件路径（时间兜底用其 LastWriteTime；可为 null）</param>
        public static CaseRecord Read(string caseDirectory, string scanRoot, string? archiveFallback, string? totalCurveFile)
        {
            (string? csvSerial, DateTime? csvTime) = TryReadSummaryCsv(caseDirectory);

            string serial = !string.IsNullOrWhiteSpace(csvSerial)
                ? csvSerial.Trim()
                : Path.GetFileName(caseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

            DateTime recordTime = csvTime
                ?? TryReadDatePath(caseDirectory, scanRoot)
                ?? TryReadLastWriteTime(totalCurveFile)
                ?? DateTime.Now;

            bool fromFile = csvTime.HasValue && !string.IsNullOrWhiteSpace(csvSerial);

            return new CaseRecord(
                caseDirectory,
                serial,
                recordTime,
                TryReadStationNumber(caseDirectory, scanRoot),
                ResolveArchiveName(archiveFallback, caseDirectory, scanRoot),
                fromFile);
        }

        /// <summary>
        /// 读汇总 CSV 首条数据行的前两列（完成时间、产品序列号）。逐行流式，不整文件读入。
        /// </summary>
        private static (string? Serial, DateTime? Time) TryReadSummaryCsv(string caseDirectory)
        {
            string? path = TryFindSummaryCsv(caseDirectory);
            if (path is null)
            {
                return (null, null);
            }

            try
            {
                int lineIndex = 0;
                foreach (string rawLine in File.ReadLines(path))
                {
                    if (string.IsNullOrWhiteSpace(rawLine))
                    {
                        continue;
                    }

                    // 第 0 行是表头
                    if (lineIndex++ == 0)
                    {
                        continue;
                    }

                    List<string> fields = WriterHelpers.ParseCsvLine(rawLine);
                    string? serial = fields.Count > 1 ? fields[1] : null;
                    DateTime? time = fields.Count > 0 ? TryParseTime(fields[0]) : null;
                    return (string.IsNullOrWhiteSpace(serial) ? null : serial, time);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 汇总 CSV 读不了不是致命问题：回退目录名/路径推导
            }

            return (null, null);
        }

        /// <summary>在明细目录内找 {SN}_汇总数据.csv（取第一个命中）</summary>
        private static string? TryFindSummaryCsv(string caseDirectory)
        {
            try
            {
                string suffix = WriterHelpers.SummarySuffix;
                foreach (string file in Directory.EnumerateFiles(caseDirectory))
                {
                    if (Path.GetFileName(file).EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        return file;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 目录不可枚举时按「无汇总 CSV」处理
            }

            return null;
        }

        private static DateTime? TryParseTime(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return null;
            }

            return DateTime.TryParseExact(text.Trim(), TimeFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime value)
                ? value
                : null;
        }

        /// <summary>
        /// 从路径中推导记录时间：自明细目录向上找连续三级 yyyy / MM / dd 目录。
        /// </summary>
        private static DateTime? TryReadDatePath(string caseDirectory, string scanRoot)
        {
            List<string> segments = SplitRelativeDirectories(caseDirectory, scanRoot);
            for (int i = 0; i + 2 < segments.Count; i++)
            {
                if (segments[i].Length == 4
                    && segments[i + 1].Length == 2
                    && segments[i + 2].Length == 2
                    && int.TryParse(segments[i], NumberStyles.None, CultureInfo.InvariantCulture, out int year)
                    && int.TryParse(segments[i + 1], NumberStyles.None, CultureInfo.InvariantCulture, out int month)
                    && int.TryParse(segments[i + 2], NumberStyles.None, CultureInfo.InvariantCulture, out int day)
                    && month is >= 1 and <= 12
                    && day is >= 1 and <= 31)
                {
                    try
                    {
                        return new DateTime(year, month, day);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        return null;
                    }
                }
            }

            return null;
        }

        /// <summary>
        /// 从路径中读取工位号：优先匹配相对路径里的本地化工位后缀（{N}#工位），其次以 # 结尾的数字前缀目录，
        /// 都未命中时再看源根自身的目录名（源根就是工位目录的情形）。
        /// </summary>
        private static int TryReadStationNumber(string caseDirectory, string scanRoot)
        {
            List<string> segments = SplitRelativeDirectories(caseDirectory, scanRoot);
            string suffixFormat = LanguageManager.Instance["TFW_StationSuffix"];

            foreach (string segment in segments)
            {
                if (TryMatchLocalizedStation(segment, suffixFormat, out int number))
                {
                    return number;
                }
            }

            foreach (string segment in segments)
            {
                if (TryMatchHashStation(segment, out int number))
                {
                    return number;
                }
            }

            // 源根自身可能就是工位目录（用户直接选中「3#工位」）：相对路径里看不到它
            string rootName = Path.GetFileName(
                scanRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (!string.IsNullOrEmpty(rootName)
                && (TryMatchLocalizedStation(rootName, suffixFormat, out int rootNumber)
                    || TryMatchHashStation(rootName, out rootNumber)))
            {
                return rootNumber;
            }

            return 1;
        }

        /// <summary>目录名是否为本地的工位后缀形式（{N}#工位）</summary>
        private static bool TryMatchLocalizedStation(string segment, string suffixFormat, out int number)
        {
            foreach (int candidate in EnumerateStationCandidates(suffixFormat))
            {
                if (string.Equals(segment, string.Format(CultureInfo.InvariantCulture, suffixFormat, candidate), StringComparison.OrdinalIgnoreCase))
                {
                    number = candidate;
                    return true;
                }
            }

            number = 0;
            return false;
        }

        /// <summary>目录名是否为「数字 + #」形式（如 3#）</summary>
        private static bool TryMatchHashStation(string segment, out int number)
        {
            if (segment.Length > 1 && segment.EndsWith('#'))
            {
                string digits = segment[..^1].Trim();
                if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
                {
                    number = parsed;
                    return true;
                }
            }

            number = 0;
            return false;
        }

        /// <summary>
        /// 档案名取值：以调用方给出的「当前数据链所在档案名」为准，不从扫描路径截取。
        /// <para>
        /// 源目录的第一级并不可信：可能是自定义分组名（如 111）、日期目录或工位目录，
        /// 截出来的名字会把工位截图上的「档案」下拉框、导出目录层级一起写错。
        /// 只有调用方没给档案名（无名数据链）时才按路径兜底推导。
        /// </para>
        /// </summary>
        private static string? ResolveArchiveName(string? archiveFallback, string caseDirectory, string scanRoot)
            => string.IsNullOrWhiteSpace(archiveFallback)
                ? TryReadArchiveName(caseDirectory, scanRoot)
                : archiveFallback.Trim();

        /// <summary>
        /// 按路径兜底推导档案名 = 明细目录相对扫描根的第一级目录名；第一级不是档案层时返回 null。
        /// <para>
        /// 老结构是 {Root}\{档案}\{N}#工位\测试结果\{SN}。源根若就选在工位目录（或更下层），
        /// 相对路径的第一级就是工位目录或「测试结果」这类结构目录 —— 这时不能把它当档案名，
        /// 否则面板上的「档案名称」会显示成工位名（如 3#工位）。
        /// 只在 <see cref="ResolveArchiveName"/> 拿不到数据链档案名时才会走到这里。
        /// </para>
        /// </summary>
        private static string? TryReadArchiveName(string caseDirectory, string scanRoot)
        {
            List<string> segments = SplitRelativeDirectories(caseDirectory, scanRoot);
            if (segments.Count == 0)
            {
                return null;
            }

            string suffixFormat = LanguageManager.Instance["TFW_StationSuffix"];
            int stationIndex = segments.FindIndex(segment =>
                TryMatchLocalizedStation(segment, suffixFormat, out _) || TryMatchHashStation(segment, out _));

            if (stationIndex == 0)
            {
                // 第一级就是工位目录 = 源根选在工位层（或更下），没有档案层：交给 archiveFallback
                return null;
            }

            if (stationIndex > 0)
            {
                return segments[0];
            }

            // 路径里没有工位层（源根选在「测试结果」这类结构目录上，或布局本身不带工位目录）：
            // 第一级是结构目录、或第一级就是明细目录本身时，同样不能当档案名
            return segments.Count > 1 && !IsStructureFolderName(segments[0]) ? segments[0] : null;
        }

        /// <summary>是否为本地的结构目录名（测试结果 / 曲线数据 / 详细数据 …）——都不能被当成档案名</summary>
        private static bool IsStructureFolderName(string name)
        {
            return string.Equals(name, WriterHelpers.ResultFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.CurveFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.PointsFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.ValuesFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.DetailsFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.ImagesFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.XlsxFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.NoArchiveFolderName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>工位号候选（1..32），避免为匹配后缀枚举无穷序列</summary>
        private static IEnumerable<int> EnumerateStationCandidates(string suffixFormat)
        {
            if (!suffixFormat.Contains("{0"))
            {
                yield break;
            }

            for (int i = 1; i <= 32; i++)
            {
                yield return i;
            }
        }

        /// <summary>把明细目录拆成相对扫描根的各级目录名（无法求相对路径时退化为绝对路径各级）</summary>
        private static List<string> SplitRelativeDirectories(string caseDirectory, string scanRoot)
        {
            string relative;
            try
            {
                relative = Path.GetRelativePath(scanRoot, caseDirectory);
            }
            catch (ArgumentException)
            {
                relative = caseDirectory;
            }

            if (relative == "." || relative.StartsWith("..", StringComparison.Ordinal))
            {
                relative = caseDirectory;
            }

            return [.. relative
                .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
                .Where(segment => segment != ".")];
        }

        private static DateTime? TryReadLastWriteTime(string? filePath)
        {
            if (string.IsNullOrWhiteSpace(filePath))
            {
                return null;
            }

            try
            {
                return File.Exists(filePath) ? File.GetLastWriteTime(filePath) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }
    }
}
