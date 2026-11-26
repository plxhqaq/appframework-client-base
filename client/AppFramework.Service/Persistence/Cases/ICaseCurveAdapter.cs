using AppFramework.Data.Processing.Models;
using AppFramework.Service.Persistence.Writers;

namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 总曲线定位器：声明「总曲线在哪个子目录、叫什么名字」。
    /// 框架只按定位器找文件，不理解业务语义。
    /// </summary>
    /// <param name="RelativeDirectory">
    /// 相对明细目录的子目录；null/空 = 不限目录（仅按文件名匹配）。
    /// 支持定位令牌（框架展开为本地化目录名）："@Curve" / "@Points" / "@Values" / "@Details" / "@Images"；其它值按字面量。
    /// </param>
    /// <param name="FileNamePattern">文件名通配（支持 <c>*</c>，<see cref="OrdinalIgnoreCase"/> 比较；不支持 <c>?</c> 与字符类）</param>
    public sealed record CaseTotalCurveLocator(string? RelativeDirectory, string FileNamePattern);

    /// <summary>
    /// 老程序曲线明细文件的列规格（目录名 / 文件名格式 / 三个列头全部由模块给）。
    /// </summary>
    /// <param name="FolderName">明细文件所在子目录名（老程序为「详细数据」字面量）</param>
    /// <param name="FileNameFormat">文件名复合格式（<c>{0}</c> 为轮次号），如 <c>运行轮次_{0}.csv</c></param>
    /// <param name="TimeColumnHeader">第 1 列列头（时间/ms）</param>
    /// <param name="XColumnHeader">第 2 列列头（X 轴）</param>
    /// <param name="YColumnHeader">第 3 列列头（Y 轴）</param>
    /// <param name="RawFileNameFormat">
    /// 「原始数据」（未经平滑/重算的采集点）文件名复合格式；null = 框架按
    /// <see cref="FileNameFormat"/> 推导（在扩展名前插入 <c>_原始数据</c>）。
    /// </param>
    public sealed record CaseCurveFileSchema(
        string FolderName,
        string FileNameFormat,
        string TimeColumnHeader,
        string XColumnHeader,
        string YColumnHeader,
        string? RawFileNameFormat = null);

    /// <summary>
    /// 批量导出所需的「模块曲线适配器」可选能力（由模块描述符实现，框架按 <c>is</c> 分派）。
    /// <para>
    /// 职责边界：模块只回答「总曲线在哪 / 怎么切成数据链输入 / 怎么拼回去 / 老结构列头是什么」，
    /// 目录扫描、去重、进度与错误归因全部由框架负责。
    /// </para>
    /// </summary>
    public interface ICaseCurveAdapter
    {
        /// <summary>总曲线在数据链输入里的键（如 "Total"）</summary>
        string TotalSourceKey { get; }

        /// <summary>
        /// 段在数据链输入里的键，按「拼接回总曲线」的顺序排列（如 ["Go","Back"] / ["Go","Back","Go2"]）。
        /// 注意与图表绘制顺序无关（两者各自声明）。
        /// </summary>
        IReadOnlyList<string> SegmentSourceKeys { get; }

        /// <summary>
        /// 按存盘结构给出总曲线定位器（按优先级顺序尝试）。
        /// </summary>
        /// <param name="layout">存盘结构</param>
        IReadOnlyList<CaseTotalCurveLocator> GetTotalCurveLocators(CaseStorageLayout layout);

        /// <summary>
        /// 把总曲线切成数据链输入。
        /// <para><paramref name="inputs"/> 必须同时包含拆出的段键与 <see cref="TotalSourceKey"/>（references "Total" 的数据链也能跑）。</para>
        /// </summary>
        /// <param name="totalCurve">总曲线</param>
        /// <param name="inputs">切出的数据链输入</param>
        /// <param name="error">失败原因（模块中文短句，框架用本地化模板包裹展示）</param>
        /// <returns>是否切分成功</returns>
        bool TrySplitTotalCurve(CurveData totalCurve, out IReadOnlyDictionary<string, CurveData> inputs, out string? error);

        /// <summary>
        /// 按 <see cref="SegmentSourceKeys"/> 顺序把段拼回总曲线（用于写老结构 _原始数据.csv 与内存源模式补齐 Total）。
        /// </summary>
        /// <param name="inputs">数据链输入</param>
        /// <param name="totalCurve">还原出的总曲线</param>
        /// <param name="error">失败原因</param>
        /// <returns>是否还原成功</returns>
        bool TryMergeInputs(IReadOnlyDictionary<string, CurveData> inputs, out CurveData? totalCurve, out string? error);

        /// <summary>老程序存盘结构的曲线明细文件规格</summary>
        CaseCurveFileSchema GetLegacyCurveFileSchema();
    }

    /// <summary>
    /// 定位器/文件名通配的匹配工具。
    /// </summary>
    public static class CaseFileNamePattern
    {
        /// <summary>
        /// 通配匹配（仅支持 <c>*</c>，忽略大小写）。
        /// </summary>
        /// <param name="pattern">通配模式（如 <c>运行轮次_*.csv</c>）</param>
        /// <param name="fileName">待匹配的文件名（不含目录）</param>
        public static bool Matches(string? pattern, string? fileName)
        {
            if (string.IsNullOrEmpty(pattern) || string.IsNullOrEmpty(fileName))
            {
                return false;
            }

            string[] parts = pattern.Split('*');
            if (parts.Length == 1)
            {
                return string.Equals(pattern, fileName, StringComparison.OrdinalIgnoreCase);
            }

            if (!fileName.StartsWith(parts[0], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            int position = parts[0].Length;
            for (int i = 1; i < parts.Length; i++)
            {
                string part = parts[i];
                bool isLast = i == parts.Length - 1;
                if (part.Length == 0)
                {
                    // 末尾的 '*'：任意后缀
                    if (isLast)
                    {
                        return true;
                    }
                    continue;
                }

                int index = fileName.IndexOf(part, position, StringComparison.OrdinalIgnoreCase);
                if (index < 0)
                {
                    return false;
                }

                if (isLast)
                {
                    return index + part.Length == fileName.Length;
                }

                position = index + part.Length;
            }

            return true;
        }
    }

    /// <summary>
    /// 定位器子目录令牌展开（内部使用；模块只写令牌，本地化目录名由框架解析）。
    /// </summary>
    internal static class CaseLocatorPaths
    {
        /// <summary>令牌 → 本地化目录名；非令牌按字面量原样返回</summary>
        public static string? Resolve(string? relativeDirectory)
        {
            if (string.IsNullOrWhiteSpace(relativeDirectory))
            {
                return null;
            }

            string token = relativeDirectory.Trim();
            return token switch
            {
                "@Curve" => WriterHelpers.CurveFolderName,
                "@Points" => WriterHelpers.PointsFolderName,
                "@Values" => WriterHelpers.ValuesFolderName,
                "@Details" => WriterHelpers.DetailsFolderName,
                "@Images" => WriterHelpers.ImagesFolderName,
                "@Result" => WriterHelpers.ResultFolderName,
                "@NoArchive" => WriterHelpers.NoArchiveFolderName,
                _ => token
            };
        }
    }
}
