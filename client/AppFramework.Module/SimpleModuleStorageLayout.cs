using System.Globalization;

namespace AppFramework.Module
{
    /// <summary>
    /// 单值判定类模块的统一存盘目录口径：
    /// {档案}/{yyyy}/{MM}/{dd}/测试结果/{SN}（无序号时省略 SN 目录）。
    /// 实时存盘与 Zip 导出共用，保证目录结构一致。
    /// </summary>
    public static class SimpleModuleStorageLayout
    {
        private static readonly object AllocationLock = new();

        public static string ResolveRunDirectory(ModuleRunLayoutContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            string archive = SanitizeSegment(context.ArchiveName, "无档案");
            string baseRelative = Path.Combine(
                archive,
                context.RecordTime.ToString("yyyy", CultureInfo.InvariantCulture),
                context.RecordTime.ToString("MM", CultureInfo.InvariantCulture),
                context.RecordTime.ToString("dd", CultureInfo.InvariantCulture),
                "测试结果");

            string serial = SanitizeSegment(context.SerialNumber, string.Empty);
            if (serial.Length == 0)
            {
                return baseRelative;
            }

            string baseDirectory = Path.Combine(context.RootPath ?? string.Empty, baseRelative);
            lock (AllocationLock)
            {
                Directory.CreateDirectory(baseDirectory);
                string directoryName = AllocateDirectoryName(baseDirectory, serial);
                return Path.Combine(baseRelative, directoryName);
            }
        }

        public static string ResolveResultRelativePath(string? serialNumber, DateTime recordTime) =>
            string.IsNullOrWhiteSpace(serialNumber)
                ? $"测试结果_{recordTime.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)}.csv"
                : SimpleResultCsv.DefaultRelativePath;

        private static string AllocateDirectoryName(string baseDirectory, string directoryName)
        {
            int maxIndex = -1;
            foreach (string existing in Directory.GetDirectories(baseDirectory))
            {
                string name = Path.GetFileName(existing);
                if (name.Equals(directoryName, StringComparison.OrdinalIgnoreCase))
                {
                    maxIndex = Math.Max(maxIndex, 0);
                    continue;
                }

                if (name.Length > directoryName.Length + 2
                    && name.StartsWith(directoryName + "(", StringComparison.OrdinalIgnoreCase)
                    && name.EndsWith(")", StringComparison.Ordinal))
                {
                    string digits = name[(directoryName.Length + 1)..^1];
                    if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
                    {
                        maxIndex = Math.Max(maxIndex, index);
                    }
                }
            }

            return maxIndex < 0 ? directoryName : $"{directoryName}({maxIndex + 1})";
        }

        private static string SanitizeSegment(string? value, string fallback)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return fallback;
            }

            char[] invalid = Path.GetInvalidFileNameChars();
            string sanitized = string.Concat(value.Trim().Select(character => invalid.Contains(character) ? '_' : character))
                .Trim()
                .TrimEnd('.');
            return sanitized.Length == 0 ? fallback : sanitized;
        }
    }
}
