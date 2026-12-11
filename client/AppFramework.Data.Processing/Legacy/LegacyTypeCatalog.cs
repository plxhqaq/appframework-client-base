namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>老程序测试项作用的曲线（由 ArchiveTestType 枚举名自带语义，不是用户输入）。</summary>
    public enum LegacyCurve
    {
        /// <summary>无曲线语义（SpaceXZero/TestStart 等不可转换类型）</summary>
        None = 0,

        /// <summary>去程曲线</summary>
        Go = 1,

        /// <summary>回程曲线</summary>
        Back = 2
    }

    /// <summary>老程序测试类型归并后的计算语义（与枚举码一一对应，见 <see cref="LegacyTypeMapping"/>）。</summary>
    public enum LegacyTestKind
    {
        /// <summary>X 区间内 Y 最大值</summary>
        MaxY,

        /// <summary>X 区间内 Y 最小值</summary>
        MinY,

        /// <summary>X 区间内 Y 平均值</summary>
        AverageY,

        /// <summary>Y 区间内 X 最大值</summary>
        MaxX,

        /// <summary>Y 区间内 X 最小值</summary>
        MinX,

        /// <summary>Y 区间内 X 平均值</summary>
        AverageX,

        /// <summary>按 Y 最近值查 X</summary>
        XByY,

        /// <summary>按 X 最近值查 Y</summary>
        YByX,

        /// <summary>凹拐点</summary>
        InflectionConcave,

        /// <summary>凸拐点</summary>
        InflectionConvex,

        /// <summary>下降沿凹拐点</summary>
        DescendingInflectionConcave,

        /// <summary>下降沿凸拐点</summary>
        DescendingInflectionConvex,

        /// <summary>谷值局部极值</summary>
        ExtremaValley,

        /// <summary>峰值局部极值</summary>
        ExtremaPeak
    }

    /// <summary>单个老测试类型的转换契约。</summary>
    public sealed class LegacyTestTypeInfo
    {
        /// <summary>ArchiveTestType 数值</summary>
        public int Code { get; init; }

        /// <summary>作用曲线</summary>
        public LegacyCurve Curve { get; init; }

        /// <summary>计算语义</summary>
        public LegacyTestKind Kind { get; init; }

        /// <summary>
        /// 显示名资源键。老程序不同版本在同一码位上放的是不同语义（24 号在扭力现场版是
        /// 「回程凹拐点」、在开发版是「去程局部谷值」），所以显示名必须随映射表给定，
        /// 不能按码全局查同一份文案。
        /// </summary>
        public string DisplayResKey { get; init; } = string.Empty;

        /// <summary>输出点集（可标点/双轴判定）；否则输出标量值</summary>
        public bool OutputsPoint => Kind is not (LegacyTestKind.AverageX or LegacyTestKind.AverageY);

        /// <summary>旧实现是否对 Y 应用 K/B 补偿（= 输出 Y 的类型）</summary>
        public bool CompensatesY => Kind is LegacyTestKind.MaxY or LegacyTestKind.MinY
            or LegacyTestKind.AverageY or LegacyTestKind.YByX;

        /// <summary>旧实现是否对 X 应用 K/B 补偿（= 输出 X 的类型）</summary>
        public bool CompensatesX => Kind is LegacyTestKind.MaxX or LegacyTestKind.MinX
            or LegacyTestKind.AverageX or LegacyTestKind.XByY;

        /// <summary>旧实现是否执行范围判定与分级（拐点/极值不判定、不分级）</summary>
        public bool SupportsJudge => Kind is not (LegacyTestKind.InflectionConcave
            or LegacyTestKind.InflectionConvex
            or LegacyTestKind.DescendingInflectionConcave
            or LegacyTestKind.DescendingInflectionConvex
            or LegacyTestKind.ExtremaValley
            or LegacyTestKind.ExtremaPeak);

        /// <summary>
        /// 判定/取值轴：输出 Y 的类型用扭矩范围（Y）判，输出 X 的类型用角度范围（X）判。
        /// 拐点/极值同时输出 X 与 Y。
        /// </summary>
        public string JudgeAxisText => CompensatesY ? "Y" : CompensatesX ? "X" : string.Empty;
    }

    /// <summary>
    /// 老程序档案测试类型映射表：把某个老程序的 <c>ArchiveTestType</c> 编号翻成可生成的计算语义。
    /// <para>
    /// 由各测试模块声明（<c>ITestModuleDescriptor.LegacyTestTypeMapping</c>），导入老档案时按
    /// <b>档案所属测试模块</b> 取表。这样做是因为老程序是各工程各自演进出来的：扭力与虚位在
    /// 20-31 段编号重叠但语义毫无关系（扭力 24=回程凹拐点，虚位 24=去程 Y 平均值），
    /// 共用一张全局表必然把一整类点翻到另一条曲线上，而且现场只能靠逐项比对数值才能发现。
    /// 新增测试模块时只需在自己的描述符里声明一张表，框架侧零改动。
    /// </para>
    /// </summary>
    public sealed class LegacyTestTypeMapping
    {
        private readonly Dictionary<int, LegacyTestTypeInfo> _map;

        /// <summary>按类型契约清单建表（码重复视为目录错误，构造即失败）。</summary>
        public LegacyTestTypeMapping(IEnumerable<LegacyTestTypeInfo> infos)
        {
            ArgumentNullException.ThrowIfNull(infos);
            _map = [];
            foreach (LegacyTestTypeInfo info in infos)
            {
                _map.Add(info.Code, info);
            }

            All = [.. _map.Values.OrderBy(info => info.Code)];
        }

        /// <summary>全部支持的类型（按枚举码升序；表格下拉框数据源）。</summary>
        public IReadOnlyList<LegacyTestTypeInfo> All { get; }

        /// <summary>按 ArchiveTestType 数值查找类型契约。</summary>
        public bool TryGet(int code, out LegacyTestTypeInfo info) => _map.TryGetValue(code, out info!);
    }

    /// <summary>
    /// 框架内置的老程序映射表（各测试模块在自己的描述符里挑一张声明；未声明映射的模块回落
    /// <see cref="Default"/>，保持改造前的导入行为）。
    /// <para>
    /// 表内容全部来自老程序源码的枚举定义，不是猜的：
    /// </para>
    /// <list type="bullet">
    /// <item><see cref="TorqueTest"/> = <c>三工位扭力工程_拐点算法优化_添加滤波算法_20260610</c>
    /// 的枚举（现场部署版本；已用现场档案 <c>168-P02-2工位-Ramp</c> 的汇总值逐项复现确认）；</item>
    /// <item><see cref="VirtualPosition"/> = <c>三工位虚位工程_有报警弹窗_20260528</c> 的枚举
    /// （20-35 是 1-17 的 <c>...ByInflectionPoint</c> 平移版，算法体只多了一个区间偏移）。</item>
    /// </list>
    /// </summary>
    public static class LegacyTypeCatalog
    {
        /// <summary>
        /// 扭力老程序映射表（<b>现场设备实际口径</b>，13 不存在）。
        /// <para>
        /// 现场设备跑的枚举来自 <c>三工位扭力工程_拐点算法优化_添加滤波算法_20260610</c>：
        /// 22/23 = 去程局部谷/峰值（GetLocalExtremaValleyInGo/GetLocalExtremaPeakInGo），
        /// 24/25 = 回程凹/凸拐点，26/27 = 回程谷/峰极值；该版本<b>没有</b>下降沿类型，也没有 28-31。
        /// </para>
        /// <para>
        /// 与仓库里 <c>三工位扭力工程_增加下降沿计算选项_20260805</c> 开发版的枚举<b>不一致</b>：
        /// 开发版把 22/23 改成下降沿拐点，在 24/25 插入「去程局部谷/峰」，
        /// 把回程拐点挤到 26/27、回程极值挤到 30/31。若按开发版解读，H1.2/OE1/OE2 这类
        /// 22/23 项会算成拐点（实测 H1.2 角度差近 1°、OE1/OE2 数值差数十），
        /// 而 Z2/Z4/Z3/H3 等 24-27 项会被全取到错误的曲线语义上。
        /// </para>
        /// <para>
        /// 28-31 在现场版本中不存在，仅为兼容开发版档案保留（按开发版语义），
        /// 现场档案不会命中；若将来出厂设备换成开发版枚举，只需按同一思路调整本表。
        /// </para>
        /// </summary>
        public static LegacyTestTypeMapping TorqueTest { get; } = new(
        [
            new LegacyTestTypeInfo { Code = 1, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MaxY, DisplayResKey = "GCW_LegacyType_1" },
            new LegacyTestTypeInfo { Code = 2, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MinY, DisplayResKey = "GCW_LegacyType_2" },
            new LegacyTestTypeInfo { Code = 3, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MaxY, DisplayResKey = "GCW_LegacyType_3" },
            new LegacyTestTypeInfo { Code = 4, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MinY, DisplayResKey = "GCW_LegacyType_4" },
            new LegacyTestTypeInfo { Code = 5, Curve = LegacyCurve.Go, Kind = LegacyTestKind.AverageY, DisplayResKey = "GCW_LegacyType_5" },
            new LegacyTestTypeInfo { Code = 6, Curve = LegacyCurve.Back, Kind = LegacyTestKind.AverageY, DisplayResKey = "GCW_LegacyType_6" },
            new LegacyTestTypeInfo { Code = 7, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MaxX, DisplayResKey = "GCW_LegacyType_7" },
            new LegacyTestTypeInfo { Code = 8, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MinX, DisplayResKey = "GCW_LegacyType_8" },
            new LegacyTestTypeInfo { Code = 9, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MaxX, DisplayResKey = "GCW_LegacyType_9" },
            new LegacyTestTypeInfo { Code = 10, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MinX, DisplayResKey = "GCW_LegacyType_10" },
            new LegacyTestTypeInfo { Code = 11, Curve = LegacyCurve.Go, Kind = LegacyTestKind.AverageX, DisplayResKey = "GCW_LegacyType_11" },
            new LegacyTestTypeInfo { Code = 12, Curve = LegacyCurve.Back, Kind = LegacyTestKind.AverageX, DisplayResKey = "GCW_LegacyType_12" },
            new LegacyTestTypeInfo { Code = 14, Curve = LegacyCurve.Go, Kind = LegacyTestKind.XByY, DisplayResKey = "GCW_LegacyType_14" },
            new LegacyTestTypeInfo { Code = 15, Curve = LegacyCurve.Back, Kind = LegacyTestKind.XByY, DisplayResKey = "GCW_LegacyType_15" },
            new LegacyTestTypeInfo { Code = 16, Curve = LegacyCurve.Go, Kind = LegacyTestKind.YByX, DisplayResKey = "GCW_LegacyType_16" },
            new LegacyTestTypeInfo { Code = 17, Curve = LegacyCurve.Back, Kind = LegacyTestKind.YByX, DisplayResKey = "GCW_LegacyType_17" },
            new LegacyTestTypeInfo { Code = 20, Curve = LegacyCurve.Go, Kind = LegacyTestKind.InflectionConcave, DisplayResKey = "GCW_LegacyType_20" },
            new LegacyTestTypeInfo { Code = 21, Curve = LegacyCurve.Go, Kind = LegacyTestKind.InflectionConvex, DisplayResKey = "GCW_LegacyType_21" },
            // 现场口径：22/23 是去程局部谷/峰值（开发版在这里放的是下降沿拐点），
            // 文案借 24/25 的「去程 局部谷/峰值」
            new LegacyTestTypeInfo { Code = 22, Curve = LegacyCurve.Go, Kind = LegacyTestKind.ExtremaValley, DisplayResKey = "GCW_LegacyType_24" },
            new LegacyTestTypeInfo { Code = 23, Curve = LegacyCurve.Go, Kind = LegacyTestKind.ExtremaPeak, DisplayResKey = "GCW_LegacyType_25" },

            // 现场口径：24/25 是回程拐点（开发版是去程极值），文案借 26/27 的「回程 凹/凸拐点」
            new LegacyTestTypeInfo { Code = 24, Curve = LegacyCurve.Back, Kind = LegacyTestKind.InflectionConcave, DisplayResKey = "GCW_LegacyType_26" },
            new LegacyTestTypeInfo { Code = 25, Curve = LegacyCurve.Back, Kind = LegacyTestKind.InflectionConvex, DisplayResKey = "GCW_LegacyType_27" },

            // 现场口径：26/27 是回程谷/峰极值（开发版是回程拐点），文案借 30/31 的「回程 局部谷/峰值」
            new LegacyTestTypeInfo { Code = 26, Curve = LegacyCurve.Back, Kind = LegacyTestKind.ExtremaValley, DisplayResKey = "GCW_LegacyType_30" },
            new LegacyTestTypeInfo { Code = 27, Curve = LegacyCurve.Back, Kind = LegacyTestKind.ExtremaPeak, DisplayResKey = "GCW_LegacyType_31" },
            new LegacyTestTypeInfo { Code = 28, Curve = LegacyCurve.Back, Kind = LegacyTestKind.DescendingInflectionConcave, DisplayResKey = "GCW_LegacyType_28" },
            new LegacyTestTypeInfo { Code = 29, Curve = LegacyCurve.Back, Kind = LegacyTestKind.DescendingInflectionConvex, DisplayResKey = "GCW_LegacyType_29" },

            // 30/31 无现场样本（10 份现场档案只用到 14/15/20-27），沿用开发版「回程极值」的回移推断
            // 为去程谷/峰，文案借 24/25 的「去程 局部谷/峰值」
            new LegacyTestTypeInfo { Code = 30, Curve = LegacyCurve.Go, Kind = LegacyTestKind.ExtremaValley, DisplayResKey = "GCW_LegacyType_24" },
            new LegacyTestTypeInfo { Code = 31, Curve = LegacyCurve.Go, Kind = LegacyTestKind.ExtremaPeak, DisplayResKey = "GCW_LegacyType_25" }
        ]);

        /// <summary>
        /// 虚位老程序映射表（<c>三工位虚位工程_有报警弹窗_20260528</c> 的枚举；开发版 20260811
        /// 已改成与扭力同构的另一套，导入该类档案需另建表）。
        /// <para>
        /// 20-35 是 <c>...ByInflectionPoint</c> 家族：与 1-17 一一对应的同名函数，区别只是先把搜索区间
        /// 按参考点 X/Y 平移（<c>GetOffsetRangeString</c>）。参考点为 0 时与 1-17 完全等价，
        /// 非 0 偏移在新程序里用「已平移后的范围串」表达，故此处按 1-17 语义落表。
        /// </para>
        /// <para>
        /// 36-38（<c>GetInflectionPoint</c>/<c>JudgeByX</c>/<c>JudgeByY</c>）只是把前置算好的参考点
        /// 直接输出/判定，本身不做曲线计算，无法映射成独立节点 → 不入表，导入时舍弃并出诊断。
        /// </para>
        /// </summary>
        public static LegacyTestTypeMapping VirtualPosition { get; } = new(
        [
            new LegacyTestTypeInfo { Code = 1, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MaxY, DisplayResKey = "GCW_LegacyType_1" },
            new LegacyTestTypeInfo { Code = 2, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MinY, DisplayResKey = "GCW_LegacyType_2" },
            new LegacyTestTypeInfo { Code = 3, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MaxY, DisplayResKey = "GCW_LegacyType_3" },
            new LegacyTestTypeInfo { Code = 4, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MinY, DisplayResKey = "GCW_LegacyType_4" },
            new LegacyTestTypeInfo { Code = 5, Curve = LegacyCurve.Go, Kind = LegacyTestKind.AverageY, DisplayResKey = "GCW_LegacyType_5" },
            new LegacyTestTypeInfo { Code = 6, Curve = LegacyCurve.Back, Kind = LegacyTestKind.AverageY, DisplayResKey = "GCW_LegacyType_6" },
            new LegacyTestTypeInfo { Code = 7, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MaxX, DisplayResKey = "GCW_LegacyType_7" },
            new LegacyTestTypeInfo { Code = 8, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MinX, DisplayResKey = "GCW_LegacyType_8" },
            new LegacyTestTypeInfo { Code = 9, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MaxX, DisplayResKey = "GCW_LegacyType_9" },
            new LegacyTestTypeInfo { Code = 10, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MinX, DisplayResKey = "GCW_LegacyType_10" },
            new LegacyTestTypeInfo { Code = 11, Curve = LegacyCurve.Go, Kind = LegacyTestKind.AverageX, DisplayResKey = "GCW_LegacyType_11" },
            new LegacyTestTypeInfo { Code = 12, Curve = LegacyCurve.Back, Kind = LegacyTestKind.AverageX, DisplayResKey = "GCW_LegacyType_12" },
            new LegacyTestTypeInfo { Code = 14, Curve = LegacyCurve.Go, Kind = LegacyTestKind.XByY, DisplayResKey = "GCW_LegacyType_14" },
            new LegacyTestTypeInfo { Code = 15, Curve = LegacyCurve.Back, Kind = LegacyTestKind.XByY, DisplayResKey = "GCW_LegacyType_15" },
            new LegacyTestTypeInfo { Code = 16, Curve = LegacyCurve.Go, Kind = LegacyTestKind.YByX, DisplayResKey = "GCW_LegacyType_16" },
            new LegacyTestTypeInfo { Code = 17, Curve = LegacyCurve.Back, Kind = LegacyTestKind.YByX, DisplayResKey = "GCW_LegacyType_17" },

            // 20-35：...ByInflectionPoint 家族，与 1-17 同语义（文案借用 1-17 的）
            new LegacyTestTypeInfo { Code = 20, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MaxY, DisplayResKey = "GCW_LegacyType_1" },
            new LegacyTestTypeInfo { Code = 21, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MinY, DisplayResKey = "GCW_LegacyType_2" },
            new LegacyTestTypeInfo { Code = 22, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MaxY, DisplayResKey = "GCW_LegacyType_3" },
            new LegacyTestTypeInfo { Code = 23, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MinY, DisplayResKey = "GCW_LegacyType_4" },
            new LegacyTestTypeInfo { Code = 24, Curve = LegacyCurve.Go, Kind = LegacyTestKind.AverageY, DisplayResKey = "GCW_LegacyType_5" },
            new LegacyTestTypeInfo { Code = 25, Curve = LegacyCurve.Back, Kind = LegacyTestKind.AverageY, DisplayResKey = "GCW_LegacyType_6" },
            new LegacyTestTypeInfo { Code = 26, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MaxX, DisplayResKey = "GCW_LegacyType_7" },
            new LegacyTestTypeInfo { Code = 27, Curve = LegacyCurve.Go, Kind = LegacyTestKind.MinX, DisplayResKey = "GCW_LegacyType_8" },
            new LegacyTestTypeInfo { Code = 28, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MaxX, DisplayResKey = "GCW_LegacyType_9" },
            new LegacyTestTypeInfo { Code = 29, Curve = LegacyCurve.Back, Kind = LegacyTestKind.MinX, DisplayResKey = "GCW_LegacyType_10" },
            new LegacyTestTypeInfo { Code = 30, Curve = LegacyCurve.Go, Kind = LegacyTestKind.AverageX, DisplayResKey = "GCW_LegacyType_11" },
            new LegacyTestTypeInfo { Code = 31, Curve = LegacyCurve.Back, Kind = LegacyTestKind.AverageX, DisplayResKey = "GCW_LegacyType_12" },
            new LegacyTestTypeInfo { Code = 32, Curve = LegacyCurve.Go, Kind = LegacyTestKind.XByY, DisplayResKey = "GCW_LegacyType_14" },
            new LegacyTestTypeInfo { Code = 33, Curve = LegacyCurve.Back, Kind = LegacyTestKind.XByY, DisplayResKey = "GCW_LegacyType_15" },
            new LegacyTestTypeInfo { Code = 34, Curve = LegacyCurve.Go, Kind = LegacyTestKind.YByX, DisplayResKey = "GCW_LegacyType_16" },
            new LegacyTestTypeInfo { Code = 35, Curve = LegacyCurve.Back, Kind = LegacyTestKind.YByX, DisplayResKey = "GCW_LegacyType_17" }
        ]);

        /// <summary>
        /// 默认映射表（模块未声明 <c>LegacyTestTypeMapping</c> 时回落）：取扭力现场口径，
        /// 与改造前的导入行为一致，保证既有模块零改动。
        /// </summary>
        public static LegacyTestTypeMapping Default => TorqueTest;
    }
}
