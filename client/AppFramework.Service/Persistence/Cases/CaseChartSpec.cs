namespace AppFramework.Service.Persistence.Cases
{
    /// <summary>
    /// 图表曲线符号（与渲染库无关的声明式描述）。
    /// </summary>
    /// <param name="Shape">符号形状：None / Circle / Square / Diamond</param>
    /// <param name="FillColorHex">填充色（"#RRGGBB"；null = 空心）</param>
    /// <param name="Size">符号尺寸（像素）</param>
    public sealed record CaseChartSymbol(string Shape, string? FillColorHex, int Size);

    /// <summary>
    /// 图表中的一条曲线（数据从数据链输入的哪个键取、画成什么样子）。
    /// </summary>
    /// <param name="Title">图例标题</param>
    /// <param name="SourceKey">数据链输入的键；<c>"@Markers"</c> 令牌表示「标注点」序列（数据来自运行结果，本曲线只声明样式）</param>
    /// <param name="ColorHex">线/符号颜色（"#RRGGBB"）</param>
    /// <param name="ShowLine">是否画连线</param>
    /// <param name="LineWidth">线宽</param>
    /// <param name="Symbol">符号（null = 不画符号）</param>
    public sealed record CaseChartCurve(
        string Title,
        string SourceKey,
        string ColorHex,
        bool ShowLine = true,
        double LineWidth = 1d,
        CaseChartSymbol? Symbol = null)
    {
        /// <summary>
        /// 标注点令牌：渲染器用框架注入的测试项标注点（拐点/局部峰谷）生成这一条系列。
        /// <para>
        /// 这条曲线本身<b>没有静态数据</b>，只声明「图例标题 + 符号样式」；点由
        /// <see cref="CaseChartMarkerCollector"/> 从运行结果里抽取后注入
        /// <see cref="CaseChartSpec.Markers"/>。
        /// </para>
        /// <para>
        /// 不要改成「按段切点（相邻曲线首尾）自动生成」：段切点是曲线转向处，老程序那里
        /// 通常<b>没有</b>测试项、也就<b>没有</b>标点，按段切点补点会凭空多一个圆点
        /// （实测 4S4Y0F8JB00676 在 X≈18.6° 的去/回程转折处多出一颗）。
        /// </para>
        /// </summary>
        public const string MarkerSeriesKey = "@Markers";
    }

    /// <summary>
    /// 图表上的一个测试项标注点（拐点/峰谷等点类输出）。
    /// <para>
    /// 与曲线不同：标注点不属于模块的静态声明，而是每次测试的运行结果，由框架在渲染前按
    /// <see cref="CaseChartMarkerCollector"/> 从测试项结果里抽取后注入 —— 模块无需感知。
    /// </para>
    /// </summary>
    /// <param name="Label">标注文字（测试项名，老程序即显示项名）</param>
    /// <param name="X">标注点 X（角度）</param>
    /// <param name="Y">标注点 Y（扭矩）</param>
    /// <param name="ColorHex">符号颜色（"#RRGGBB"；null = 黑色）</param>
    /// <param name="LabelColorHex">文字颜色（"#RRGGBB"；null = 跟随符号色）</param>
    public sealed record CaseChartMarker(
        string Label,
        double X,
        double Y,
        string? ColorHex = null,
        string? LabelColorHex = null);

    /// <summary>
    /// 图表声明式规格（标题/轴/范围/网格/字号/画布/曲线），模块只给参数，框架负责渲染。
    /// </summary>
    /// <param name="Title">图表标题</param>
    /// <param name="XTitle">X 轴标题</param>
    /// <param name="YTitle">Y 轴标题</param>
    /// <param name="XMin">X 轴下限</param>
    /// <param name="XMax">X 轴上限</param>
    /// <param name="YMin">Y 轴下限</param>
    /// <param name="YMax">Y 轴上限</param>
    /// <param name="XMinorStep">X 轴次刻度（null = 后端默认）</param>
    /// <param name="ShowXMajorGrid">是否显示 X 主网格</param>
    /// <param name="ShowYMajorGrid">是否显示 Y 主网格</param>
    /// <param name="UseTenPowerOnY">Y 轴是否用 10 的幂标记</param>
    /// <param name="TitleFontSize">标题字号</param>
    /// <param name="LegendFontSize">图例字号</param>
    /// <param name="FontFamily">字体族（显式指定，避免依赖机器默认字体漂移）</param>
    /// <param name="CanvasWidth">画布宽（0 = 后端默认；老结构为 624）</param>
    /// <param name="CanvasHeight">画布高（0 = 后端默认；老结构为 389）</param>
    /// <param name="Curves">曲线（顺序 = 图例顺序）</param>
    /// <param name="AutoScaleRange">
    /// 是否按曲线数据自适应轴范围。为 true 时 XMin/XMax/YMin/YMax 只作「无数据时的兜底」，
    /// 后端会按整条曲线的数据范围（含少量留白）重新计算 —— 截图必须看得到整条曲线，
    /// 不能像固定范围那样把超出默认区间的曲线裁掉。
    /// </param>
    /// <param name="Markers">
    /// 测试项标注点（拐点/峰谷）。<b>由框架注入</b>，模块的规格提供者不需要填；
    /// 老结构后端会把这些点画在曲线上（不受输出列表“隐藏”影响，与老程序一致），
    /// 新结构后端可忽略。
    /// </param>
    public sealed record CaseChartSpec(
        string Title,
        string XTitle,
        string YTitle,
        double XMin,
        double XMax,
        double YMin,
        double YMax,
        double? XMinorStep = null,
        bool ShowXMajorGrid = true,
        bool ShowYMajorGrid = true,
        bool UseTenPowerOnY = false,
        double TitleFontSize = 15,
        double LegendFontSize = 12,
        string FontFamily = "Arial",
        int CanvasWidth = 0,
        int CanvasHeight = 0,
        IReadOnlyList<CaseChartCurve>? Curves = null,
        bool AutoScaleRange = false,
        IReadOnlyList<CaseChartMarker>? Markers = null);

    /// <summary>
    /// 图表规格的渲染上下文（模块可据序列号/工位/档案/时间/目标结构给出不同规格）。
    /// </summary>
    /// <param name="SerialNumber">产品序列号</param>
    /// <param name="StationNumber">工位号</param>
    /// <param name="ArchiveName">档案名</param>
    /// <param name="RecordTime">测试完成时间</param>
    /// <param name="TargetLayout">目标存盘结构</param>
    public sealed record CaseChartRenderContext(
        string SerialNumber,
        int StationNumber,
        string? ArchiveName,
        DateTime RecordTime,
        CaseStorageLayout TargetLayout);

    /// <summary>
    /// 「图表长什么样」的声明式提供者（模块实现，可选能力）。
    /// </summary>
    public interface ICaseChartSpecProvider
    {
        /// <summary>按上下文给出图表规格</summary>
        /// <param name="context">渲染上下文</param>
        CaseChartSpec GetChartSpec(CaseChartRenderContext context);
    }
}
