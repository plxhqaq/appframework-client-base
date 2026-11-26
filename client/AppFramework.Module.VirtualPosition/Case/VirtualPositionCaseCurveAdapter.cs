using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Shared;
using AppFramework.Service.Persistence.Cases;

namespace AppFramework.Module.VirtualPosition.Case
{
    /// <summary>
    /// 虚位测试的批量导出曲线适配器：把「总曲线」按位移方向切成去程/回程/二次去程三段。
    /// <para>
    /// 职责边界（对应需求 7）：模块只回答「总曲线在哪、怎么切成数据链输入、怎么拼回去、老结构列头是什么」；
    /// 目录扫描、去重、进度与错误归因全部由框架负责。切段数学复用共享的
    /// <see cref="CurveSegmenter"/>，模块这里只决定「切成几段、段名叫什么」。
    /// </para>
    /// <para>
    /// 三段顺序 = <c>VirtualPositionContext.BuildTotalCurve()</c> 的真实拼接顺序（Go → Back → Go2），
    /// 与老程序采集相位一致；注意它与图表绘制顺序（Go → Go2 → Back）<b>不同</b>，两者各自声明。
    /// </para>
    /// </summary>
    public sealed class VirtualPositionCaseCurveAdapter : ICaseCurveAdapter
    {
        /// <summary>总曲线在数据链输入里的键</summary>
        public const string TotalKey = "Total";

        /// <summary>去程段键</summary>
        public const string GoKey = "Go";

        /// <summary>回程段键</summary>
        public const string BackKey = "Back";

        /// <summary>二次去程段键</summary>
        public const string Go2Key = "Go2";

        /// <summary>老结构曲线明细目录名（老程序固定中文，不随界面语言变化）</summary>
        public const string LegacyFolderName = "详细数据";

        /// <summary>虚位总曲线应切出的段数（去程 + 回程 + 二次去程）</summary>
        public const int ExpectedSegmentCount = 3;

        /// <summary>单例（描述符纯委托，无状态）</summary>
        public static VirtualPositionCaseCurveAdapter Instance { get; } = new();

        /// <inheritdoc />
        public string TotalSourceKey => TotalKey;

        /// <inheritdoc />
        /// <remarks>顺序即「拼回总曲线」的顺序（= 采集相位顺序），与图表绘制顺序无关。</remarks>
        public IReadOnlyList<string> SegmentSourceKeys { get; } = [GoKey, BackKey, Go2Key];

        /// <inheritdoc />
        public IReadOnlyList<CaseTotalCurveLocator> GetTotalCurveLocators(CaseStorageLayout layout)
        {
            return layout == CaseStorageLayout.Legacy
                ? [new CaseTotalCurveLocator(LegacyFolderName, "运行轮次_*.csv"), new CaseTotalCurveLocator(null, "运行轮次_*.csv")]
                : [new CaseTotalCurveLocator("@Curve", "Total.csv"), new CaseTotalCurveLocator(null, "Total.csv")];
        }

        /// <inheritdoc />
        public bool TrySplitTotalCurve(
            CurveData totalCurve, out IReadOnlyDictionary<string, CurveData> inputs, out string? error)
        {
            ArgumentNullException.ThrowIfNull(totalCurve);

            inputs = new Dictionary<string, CurveData>(StringComparer.Ordinal);
            error = null;

            IReadOnlyList<CurveSegment> segments = CurveSegmenter.SplitByXDirectionChange(totalCurve);
            if (segments.Count != ExpectedSegmentCount)
            {
                error = $"虚位总曲线按位移方向切出的段数为 {segments.Count}，应为 {ExpectedSegmentCount}（去程/回程/二次去程）";
                return false;
            }

            inputs = new Dictionary<string, CurveData>(StringComparer.Ordinal)
            {
                [GoKey] = CurveSegmenter.Slice(totalCurve, segments[0].Start, segments[0].Count),
                [BackKey] = CurveSegmenter.Slice(totalCurve, segments[1].Start, segments[1].Count),
                [Go2Key] = CurveSegmenter.Slice(totalCurve, segments[2].Start, segments[2].Count),
                // Total 一并给出：数据链里直接引用 Total 数据源时同样能跑
                [TotalKey] = totalCurve,
            };
            return true;
        }

        /// <inheritdoc />
        public bool TryMergeInputs(
            IReadOnlyDictionary<string, CurveData> inputs, out CurveData? totalCurve, out string? error)
        {
            totalCurve = null;
            error = null;

            if (inputs is null)
            {
                error = "数据链输入为空";
                return false;
            }

            List<CurveData> parts = new(SegmentSourceKeys.Count);
            foreach (string key in SegmentSourceKeys)
            {
                if (!inputs.TryGetValue(key, out CurveData? part) || part is null || part.IsEmpty)
                {
                    error = $"缺少曲线数据：{key}";
                    return false;
                }

                parts.Add(part);
            }

            totalCurve = CurveSegmenter.Concat(parts);
            return true;
        }

        /// <inheritdoc />
        public CaseCurveFileSchema GetLegacyCurveFileSchema() => new(
            FolderName: LegacyFolderName,
            FileNameFormat: "运行轮次_{0}.csv",
            TimeColumnHeader: "时间（ms）",
            XColumnHeader: "角度（°）",
            YColumnHeader: "扭矩（N.mm）",
            RawFileNameFormat: "运行轮次_{0}_原始数据.csv");
    }
}
