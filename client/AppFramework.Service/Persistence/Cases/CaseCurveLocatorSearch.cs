using AppFramework.Service.Persistence.Writers;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 按模块声明的 <see cref="CaseTotalCurveLocator"/> 在一条明细目录里定位总曲线文件。
    /// <para>
    /// 匹配规则（确定性，避免"同一目录多个候选"时结果漂移）：
    /// 取所有命中文件里文件名最短者（同长度按序数忽略大小写），
    /// 这样 <c>运行轮次_1.csv</c> 会优先于 <c>运行轮次_1_原始数据.csv</c>。
    /// </para>
    /// </summary>
    internal static class CaseCurveLocatorSearch
    {
        /// <summary>不限目录时向下递归搜索的最大层数</summary>
        private const int MaxSearchDepth = 3;

        /// <summary>
        /// 按定位器找文件。
        /// </summary>
        /// <param name="caseDirectory">明细运行目录</param>
        /// <param name="locator">模块给出的定位器</param>
        /// <returns>命中文件绝对路径；未命中为 null</returns>
        public static string? Find(string caseDirectory, CaseTotalCurveLocator locator)
        {
            if (locator is null || string.IsNullOrWhiteSpace(locator.FileNamePattern))
            {
                return null;
            }

            string? relative = CaseLocatorPaths.Resolve(locator.RelativeDirectory);
            string searchRoot = string.IsNullOrEmpty(relative)
                ? caseDirectory
                : Path.Combine(caseDirectory, relative);

            if (!Directory.Exists(searchRoot))
            {
                return null;
            }

            return FindBest(searchRoot, locator.FileNamePattern, MaxSearchDepth);
        }

        /// <summary>
        /// 按模块定位器序列逐条尝试，返回第一个命中的文件。
        /// </summary>
        public static string? FindFirst(string caseDirectory, IReadOnlyList<CaseTotalCurveLocator> locators)
        {
            foreach (CaseTotalCurveLocator locator in locators)
            {
                string? found = Find(caseDirectory, locator);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }

        private static string? FindBest(string directory, string pattern, int depth)
        {
            string? best = null;
            foreach (string file in EnumerateFilesSafe(directory))
            {
                if (CaseFileNamePattern.Matches(pattern, Path.GetFileName(file)))
                {
                    best = PreferShorterName(best, file);
                }
            }

            if (depth <= 0)
            {
                return best;
            }

            foreach (string child in EnumerateDirectoriesSafe(directory))
            {
                string name = Path.GetFileName(child);
                if (name.Equals(WriterHelpers.ImagesFolderName, StringComparison.OrdinalIgnoreCase))
                {
                    // 图像目录不含曲线数据，跳过以免无谓 IO
                    continue;
                }

                string? found = FindBest(child, pattern, depth - 1);
                if (found is not null)
                {
                    best = PreferShorterName(best, found);
                }
            }

            return best;
        }

        private static string PreferShorterName(string? current, string candidate)
        {
            if (current is null)
            {
                return candidate;
            }

            int currentLength = Path.GetFileName(current).Length;
            int candidateLength = Path.GetFileName(candidate).Length;
            if (candidateLength != currentLength)
            {
                return candidateLength < currentLength ? candidate : current;
            }

            return string.Compare(Path.GetFileName(candidate), Path.GetFileName(current), StringComparison.OrdinalIgnoreCase) < 0
                ? candidate
                : current;
        }

        private static IEnumerable<string> EnumerateFilesSafe(string directory)
        {
            try
            {
                return Directory.EnumerateFiles(directory).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }

        private static IEnumerable<string> EnumerateDirectoriesSafe(string directory)
        {
            try
            {
                return Directory.EnumerateDirectories(directory).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return [];
            }
        }
    }
}
