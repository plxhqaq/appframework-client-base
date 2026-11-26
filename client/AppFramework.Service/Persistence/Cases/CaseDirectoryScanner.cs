using AppFramework.Service.Persistence.Writers;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 明细目录扫描器（框架通用能力，不认识业务语义）。
    /// <para>
    /// 广度优先遍历用户选择的总目录，按存盘结构的「运行目录特征」识别每一条明细数据；
    /// 命中即认定为一条 case 并停止下钻，避免把「曲线数据」这类子目录当成新 case。
    /// </para>
    /// </summary>
    public static class CaseDirectoryScanner
    {
        /// <summary>始终跳过的目录名（构建产物 / 系统卷信息）</summary>
        private static readonly HashSet<string> SkippedDirectoryNames = new(StringComparer.OrdinalIgnoreCase)
        {
            "bin",
            "obj",
            ".vs",
            ".git",
            "System Volume Information"
        };

        /// <summary>
        /// 扫描目录树识别明细数据。
        /// </summary>
        /// <param name="rootDirectory">总目录（用户选择）</param>
        /// <param name="layout">源的存盘结构</param>
        /// <param name="archiveFallback">当前数据链所在档案名（非空即以它为准，不从源路径截取）</param>
        /// <param name="excludedDirectory">需跳过的目录（通常为本次导出的目标根，防止自我吞噬）</param>
        /// <param name="adapter">模块曲线适配器（可选；提供时可用总曲线文件时间作为记录时间的最后兜底）</param>
        public static CaseScanResult Scan(
            string rootDirectory,
            CaseStorageLayout layout,
            string? archiveFallback = null,
            string? excludedDirectory = null,
            ICaseCurveAdapter? adapter = null)
        {
            List<CaseRecord> cases = [];
            List<string> warnings = [];

            if (string.IsNullOrWhiteSpace(rootDirectory) || !Directory.Exists(rootDirectory))
            {
                return new CaseScanResult(cases, warnings);
            }

            string root = Path.GetFullPath(rootDirectory);
            string? excluded = string.IsNullOrWhiteSpace(excludedDirectory)
                ? null
                : Path.GetFullPath(excludedDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

            Queue<string> pending = new();
            pending.Enqueue(root);
            while (pending.Count > 0)
            {
                string directory = pending.Dequeue();

                if (IsRunDirectory(directory, layout))
                {
                    cases.Add(CaseTestInfoReader.Read(
                        directory, root, archiveFallback, FindTotalCurveFile(directory, layout, adapter)));
                    continue;
                }

                IEnumerable<string> children;
                try
                {
                    children = Directory.EnumerateDirectories(directory);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    warnings.Add($"{directory}: {ex.Message}");
                    continue;
                }

                foreach (string child in children)
                {
                    if (ShouldSkip(child, excluded))
                    {
                        continue;
                    }

                    pending.Enqueue(child);
                }
            }

            cases.Sort(static (left, right) =>
            {
                int byTime = left.RecordTime.CompareTo(right.RecordTime);
                return byTime != 0
                    ? byTime
                    : string.Compare(left.SerialNumber, right.SerialNumber, StringComparison.OrdinalIgnoreCase);
            });

            return new CaseScanResult(cases, warnings);
        }

        /// <summary>
        /// 判断一个目录是否为「一次运行」的明细目录。
        /// <list type="bullet">
        /// <item>Legacy：含「详细数据」子目录，或含 {SN}_汇总数据.csv</item>
        /// <item>Current：含任一已知数据子目录（曲线/点/数值/详细/图像存档），或含 {SN}_汇总数据.csv</item>
        /// </list>
        /// </summary>
        private static bool IsRunDirectory(string directory, CaseStorageLayout layout)
        {
            try
            {
                string suffix = WriterHelpers.SummarySuffix;
                foreach (string file in Directory.EnumerateFiles(directory))
                {
                    if (Path.GetFileName(file).EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }
                }

                foreach (string child in Directory.EnumerateDirectories(directory))
                {
                    string name = Path.GetFileName(child);
                    if (layout == CaseStorageLayout.Legacy)
                    {
                        if (string.Equals(name, WriterHelpers.DetailsFolderName, StringComparison.OrdinalIgnoreCase))
                        {
                            return true;
                        }
                    }
                    else if (IsKnownDataFolder(name))
                    {
                        return true;
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // 不可访问的目录按「不是运行目录」处理，继续扫描兄弟目录
            }

            return false;
        }

        /// <summary>当前结构的已知数据子目录名（任一存在即认定为运行目录）</summary>
        private static bool IsKnownDataFolder(string name)
        {
            return string.Equals(name, WriterHelpers.CurveFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.PointsFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.ValuesFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.DetailsFolderName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(name, WriterHelpers.ImagesFolderName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>跳过：目标导出根、构建产物、隐藏/系统目录</summary>
        private static bool ShouldSkip(string directory, string? excluded)
        {
            if (excluded is not null)
            {
                string normalized = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (string.Equals(normalized, excluded, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            string name = Path.GetFileName(directory);
            if (SkippedDirectoryNames.Contains(name))
            {
                return true;
            }

            try
            {
                FileAttributes attributes = File.GetAttributes(directory);
                return attributes.HasFlag(FileAttributes.Hidden) || attributes.HasFlag(FileAttributes.System);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }

        /// <summary>
        /// 按模块定位器找总曲线文件（仅用于记录时间的最后兜底；找不到返回 null）。
        /// </summary>
        private static string? FindTotalCurveFile(string caseDirectory, CaseStorageLayout layout, ICaseCurveAdapter? adapter)
        {
            if (adapter is null)
            {
                return null;
            }

            foreach (CaseTotalCurveLocator locator in adapter.GetTotalCurveLocators(layout))
            {
                string? found = CaseCurveLocatorSearch.Find(caseDirectory, locator);
                if (found is not null)
                {
                    return found;
                }
            }

            return null;
        }
    }
}
