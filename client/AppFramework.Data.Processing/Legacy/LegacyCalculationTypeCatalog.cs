namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>
    /// 老程序计算项的类别语义（除自定义表达式外，均对应新区间增强/坐标取值增强节点的能力）。
    /// </summary>
    public enum LegacyCalculationKind
    {
        /// <summary>自定义表达式（Flee），映射为 Math.Expression 节点</summary>
        CustomFormula,

        /// <summary>区间统计（在参考点偏移区间内做 Max/Min/Average），映射为 Curve.SectionStatisticsEnhanced</summary>
        Interval,

        /// <summary>按最近值查另一轴坐标（参考点偏移），映射为 Curve.CoordinateEnhanced</summary>
        Lookup
    }

    /// <summary>
    /// 单个老计算类型的转换契约（与 <see cref="LegacyTypeCatalog"/> 的测试项目录并列，
    /// 这里描述的是 <c>ArchiveCalculateTestType</c> 的语义）。
    /// </summary>
    public sealed class LegacyCalculationTypeInfo
    {
        /// <summary>ArchiveCalculateTestType 数值（0 = CustomFormula，1-12 = Interval，14-17 = Lookup）</summary>
        public int Code { get; init; }

        /// <summary>作用曲线（由 InGo/InBack 枚举名语义决定，不是用户输入）</summary>
        public LegacyCurve Curve { get; init; }

        /// <summary>计算语义类别</summary>
        public LegacyCalculationKind Kind { get; init; }

        // ===== Interval 参数（SectionStatisticsEnhanced）=====

        /// <summary>
        /// 统计轴：Y（在 X 区间内统计 Y）或 X（在 Y 区间内统计 X）。
        /// Interval 类有效；CustomFormula/Lookup 为 null。
        /// </summary>
        public string? StatisticsAxis { get; init; }

        /// <summary>统计项（"Max"/"Min"/"Average"）；仅 Interval 有效。</summary>
        public string? Statistic { get; init; }

        // ===== Lookup 参数（CoordinateEnhanced）=====

        /// <summary>
        /// 查询轴（目标值所在的轴）："Y" = 由 Y 查 X 并输出 X，"X" = 由 X 查 Y 并输出 Y；仅 Lookup 有效。
        /// </summary>
        public string? QueryAxis { get; init; }

        /// <summary>
        /// 结果所在轴（输出节点判定轴用）：Interval 取 <see cref="StatisticsAxis"/>；
        /// Lookup 取查询轴的另一轴（由 Y 查 X 则结果在 X）。
        /// </summary>
        public string? OutputAxis => Kind switch
        {
            LegacyCalculationKind.Lookup => QueryAxis switch
            {
                "X" => "Y",
                "Y" => "X",
                _ => null
            },
            _ => StatisticsAxis
        };

        /// <summary>
        /// 此类型是否要求有参考点（增强/查找类型需要，CustomFormula 不需要）。
        /// </summary>
        public bool RequiresReferencePoint => Kind is LegacyCalculationKind.Interval or LegacyCalculationKind.Lookup;
    }

    /// <summary>
    /// 老程序 <c>ArchiveCalculateTestType</c> 支持目录（扭力工程 20260805 枚举全集：
    /// 0/1-12/14-17；虚位工程多出的类型不在此表，导入时舍弃）。
    /// </summary>
    public static class LegacyCalculationTypeCatalog
    {
        private static readonly Dictionary<int, LegacyCalculationTypeInfo> Map = new()
        {
            // 0 = CustomFormula（无曲线语义，Curve = None）
            [0] = new() { Code = 0, Curve = LegacyCurve.None, Kind = LegacyCalculationKind.CustomFormula },

            // 1-6：在 X 区间内统计 Y（axis=Y）
            [1] = new() { Code = 1,  Curve = LegacyCurve.Go,   Kind = LegacyCalculationKind.Interval, StatisticsAxis = "Y", Statistic = "Max" },
            [2] = new() { Code = 2,  Curve = LegacyCurve.Go,   Kind = LegacyCalculationKind.Interval, StatisticsAxis = "Y", Statistic = "Min" },
            [3] = new() { Code = 3,  Curve = LegacyCurve.Back, Kind = LegacyCalculationKind.Interval, StatisticsAxis = "Y", Statistic = "Max" },
            [4] = new() { Code = 4,  Curve = LegacyCurve.Back, Kind = LegacyCalculationKind.Interval, StatisticsAxis = "Y", Statistic = "Min" },
            [5] = new() { Code = 5,  Curve = LegacyCurve.Go,   Kind = LegacyCalculationKind.Interval, StatisticsAxis = "Y", Statistic = "Average" },
            [6] = new() { Code = 6,  Curve = LegacyCurve.Back, Kind = LegacyCalculationKind.Interval, StatisticsAxis = "Y", Statistic = "Average" },

            // 7-12：在 Y 区间内统计 X（axis=X）
            [7]  = new() { Code = 7,  Curve = LegacyCurve.Go,   Kind = LegacyCalculationKind.Interval, StatisticsAxis = "X", Statistic = "Max" },
            [8]  = new() { Code = 8,  Curve = LegacyCurve.Go,   Kind = LegacyCalculationKind.Interval, StatisticsAxis = "X", Statistic = "Min" },
            [9]  = new() { Code = 9,  Curve = LegacyCurve.Back, Kind = LegacyCalculationKind.Interval, StatisticsAxis = "X", Statistic = "Max" },
            [10] = new() { Code = 10, Curve = LegacyCurve.Back, Kind = LegacyCalculationKind.Interval, StatisticsAxis = "X", Statistic = "Min" },
            [11] = new() { Code = 11, Curve = LegacyCurve.Go,   Kind = LegacyCalculationKind.Interval, StatisticsAxis = "X", Statistic = "Average" },
            [12] = new() { Code = 12, Curve = LegacyCurve.Back, Kind = LegacyCalculationKind.Interval, StatisticsAxis = "X", Statistic = "Average" },

            // 14-15：XByY（由 Y 查 X，查询轴 Y，输出 X）
            [14] = new() { Code = 14, Curve = LegacyCurve.Go,   Kind = LegacyCalculationKind.Lookup, QueryAxis = "Y" },
            [15] = new() { Code = 15, Curve = LegacyCurve.Back, Kind = LegacyCalculationKind.Lookup, QueryAxis = "Y" },

            // 16-17：YByX（由 X 查 Y，查询轴 X，输出 Y）
            [16] = new() { Code = 16, Curve = LegacyCurve.Go,   Kind = LegacyCalculationKind.Lookup, QueryAxis = "X" },
            [17] = new() { Code = 17, Curve = LegacyCurve.Back, Kind = LegacyCalculationKind.Lookup, QueryAxis = "X" },
        };

        /// <summary>全部支持的计算类型（按枚举码升序；向导下拉数据源）。</summary>
        public static IReadOnlyList<LegacyCalculationTypeInfo> All { get; } = [.. Map.Values.OrderBy(i => i.Code)];

        /// <summary>按 ArchiveCalculateTestType 数值查找类型契约。</summary>
        public static bool TryGet(int code, out LegacyCalculationTypeInfo info) => Map.TryGetValue(code, out info!);
    }
}
