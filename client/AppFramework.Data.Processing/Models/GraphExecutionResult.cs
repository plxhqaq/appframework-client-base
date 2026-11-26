namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 数据链图执行结果。
    /// <see cref="ItemResults"/> 为输出节点（测试项）结果，是工位界面显示的统一来源；
    /// 数据保存仅在图中存在 <see cref="PersistenceRequests"/> 时才随之持久化。
    /// <see cref="NodeResults"/> 为全部节点的执行结果（调试与中间曲线消费）。
    /// </summary>
    public sealed class GraphExecutionResult
    {
        /// <summary>
        /// 输出节点（测试项）结果列表（按输出项排序号升序，同号保持执行顺序；禁用的输出节点不产出结果）
        /// </summary>
        public IReadOnlyList<TestItemResult> ItemResults { get; init; } = [];

        /// <summary>
        /// 全部已执行节点的结果（按拓扑执行顺序；含中间节点的输出载荷）
        /// </summary>
        public IReadOnlyList<NodeExecutionResult> NodeResults { get; init; } = [];

        /// <summary>
        /// 总结果：按图级 <see cref="ProcessingGraphDefinition.OverallJudgeLogic"/> 在「参与总结果判定」的
        /// 启用输出项上求值（与 = 全部 OK；或 = 任一 OK）；无参与项时保持 OK
        /// </summary>
        public bool OverallOk { get; init; }

        /// <summary>
        /// 总等级：取图级 <see cref="ProcessingGraphDefinition.OverallLevelSourceId"/> 指向的输出项命中等级；
        /// 未指定来源、来源项被禁用/删除/本轮未产出或未命中分级时为 null = 不显示总等级
        /// </summary>
        public string? OverallLevel { get; init; }

        /// <summary>
        /// 总等级文字颜色（"#RRGGBB"；= 决定总等级的那一项命中分级的 Color；无则为 null 走界面回退）
        /// </summary>
        public string? OverallLevelTextColor { get; init; }

        /// <summary>
        /// 总等级背景颜色（"#RRGGBB"；= 决定总等级的那一项命中分级的 BackgroundColor；空=未设置）
        /// </summary>
        public string? OverallLevelBackgroundColor { get; init; }

        /// <summary>
        /// 输入曲线为空（采集未产出数据时整个图跳过的标记）
        /// </summary>
        public bool IsEmptyCurve { get; init; }

        /// <summary>
        /// 持久化请求列表（数据持久化节点逐节点收集的上游输出；
        /// 供外部保存链路（实时存盘/数据库存档）消费；无持久化节点时为空）
        /// </summary>
        public IReadOnlyList<PersistenceRequest> PersistenceRequests { get; init; } = [];

        /// <summary>
        /// 曲线显示请求列表（曲线输出节点逐节点收集的界面显示参数；
        /// 工位图表据此确定显示哪几条曲线及颜色；无曲线输出节点时为空）
        /// </summary>
        public IReadOnlyList<CurveDisplayRequest> CurveDisplayRequests { get; init; } = [];

        /// <summary>
        /// 创建空曲线结果
        /// </summary>
        public static GraphExecutionResult Empty()
        {
            return new GraphExecutionResult { OverallOk = false, IsEmptyCurve = true };
        }
    }

    /// <summary>
    /// 测试项结果（输出节点结果；字段形状对齐工位界面 TestItemResultViewModel 消费习惯）。
    /// </summary>
    public sealed class TestItemResult
    {
        /// <summary>
        /// 测试项名称（输出节点 Name）
        /// </summary>
        public string ItemName { get; init; } = string.Empty;

        /// <summary>
        /// 计算是否成功（计算层面）
        /// </summary>
        public bool IsSuccess { get; init; }

        /// <summary>
        /// 失败时的错误信息
        /// </summary>
        public string? Error { get; init; }

        /// <summary>
        /// 判定值：点类型 = 分级基准轴（XAndY 时取 <see cref="GraphNode.LevelAxis"/> 选择的轴，其余为判定轴）补偿后的值；
        /// 值类型 = value*K+B 补偿值
        /// </summary>
        public double? Value { get; init; }

        /// <summary>
        /// 范围判定结果（补偿值在 JudgeRange 内为 true；无判定范围时为 true）
        /// </summary>
        public bool IsOk { get; init; }

        /// <summary>
        /// 命中的分级名称（无分级或未命中时为 null）
        /// </summary>
        public string? Level { get; init; }

        /// <summary>
        /// 命中分级的显示文字颜色（"#RRGGBB"，取自命中的 <see cref="LevelRule.Color"/>；未命中为 null）
        /// </summary>
        public string? LevelTextColor { get; init; }

        /// <summary>
        /// 命中分级的背景显示颜色（"#RRGGBB"，取自命中的 <see cref="LevelRule.BackgroundColor"/>；未配置为空）
        /// </summary>
        public string? LevelBackgroundColor { get; init; }

        /// <summary>
        /// 曲线标注点（上游算法输出的首个点；工位界面据此在曲线上打标）
        /// </summary>
        public CurvePoint? Marker { get; init; }

        /// <summary>
        /// 图表标点显示（点类型输出节点配置；false=不显示标点）
        /// </summary>
        public bool MarkerVisible { get; init; } = true;

        /// <summary>
        /// 图表标注是否显示文字（点类型输出节点配置；false=仅显示标点）
        /// </summary>
        public bool MarkerShowLabel { get; init; } = true;

        /// <summary>
        /// 图表标点颜色（"#RRGGBB"；空=按判定结果自动 OK 绿/NG 红）
        /// </summary>
        public string? MarkerColor { get; init; }

        /// <summary>
        /// 图表标注文字颜色（"#RRGGBB"；空=跟随标点颜色）
        /// </summary>
        public string? MarkerLabelColor { get; init; }

        /// <summary>
        /// 产出 <see cref="Marker"/> 的上游算法节点 ToolId（输出节点自身带 ToolId 时取自身；
        /// 无上游算法节点 / 非点输出为 null）。老结构图表据此只标「拐点 / 局部峰谷」。默认不落盘（null 省略）。
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore(
            Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? MarkerSourceToolId { get; init; }

        /// <summary>
        /// 点输出 X 补偿后值（仅输出轴包含 X 时有值；仅 Y 输出/非点输出为 null）
        /// </summary>
        public double? XValue { get; init; }

        /// <summary>
        /// 点输出 Y 补偿后值（仅输出轴包含 Y 时有值；仅 X 输出/非点输出为 null）
        /// </summary>
        public double? YValue { get; init; }

        /// <summary>
        /// 输出轴（None=非点输出；X/Y=仅该轴有输出值；XAndY=两轴均有输出值）
        /// </summary>
        public OutputAxis OutputAxis { get; init; }

        /// <summary>
        /// 是否执行了判定（判定范围存在；false=未判定项：IsOk 恒 true、界面显示"-"、不影响整体 OK）
        /// </summary>
        public bool IsJudged { get; init; }

        /// <summary>
        /// 点输出 X 命名（空→界面显示默认名）
        /// </summary>
        public string? XLabel { get; init; }

        /// <summary>
        /// 点输出 Y 命名（空→界面显示默认名）
        /// </summary>
        public string? YLabel { get; init; }

        /// <summary>
        /// 值输出命名（空→界面显示通用值名）
        /// </summary>
        public string? ValueLabel { get; init; }

        /// <summary>
        /// 字符串输出原始值（字符串类型测试项；数值列为 null，界面显示原文且结果恒 OK）
        /// </summary>
        public string? StringValue { get; init; }

        /// <summary>
        /// 输出项排序号（显示与保存顺序；小号在前）
        /// </summary>
        public int SortNumber { get; init; }

        /// <summary>
        /// 产出本测试项的输出节点 Id（图级总等级来源按 Id 精确匹配；节点名可被用户改，Id 才是稳定键）
        /// </summary>
        public string NodeId { get; init; } = string.Empty;

        /// <summary>
        /// 是否在结果列表隐藏显示（对标老程序 IsHidden；工位界面过滤用）
        /// </summary>
        public bool IsHidden { get; init; }

        /// <summary>
        /// 是否计算项（来自输出节点 <see cref="GraphNode.IsCalculatedItem"/>）。
        /// 老结构汇总 CSV 据此给数值列加「计算值」后缀；新结构不使用。默认不落盘（false 省略）。
        /// </summary>
        [System.Text.Json.Serialization.JsonIgnore(
            Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsCalculatedItem { get; init; }

        /// <summary>
        /// 是否应持久化保存（引擎按图拓扑填充：仅当该测试项的产出节点直接连到数据持久化节点时为 true；
        /// 服务层据此筛选哪些项写入 payload）
        /// </summary>
        public bool ShouldPersist { get; set; }

        /// <summary>
        /// 测试项单位（如 "kgf"/"mm"；模块自持结果直接填写，数据链模块为 null 表示未声明）
        /// </summary>
        public string? Unit { get; init; }

        /// <summary>
        /// 判定下限（非数据链来源的模块自持结果填写；null = 未声明，上传通道输出空/0）
        /// </summary>
        public double? MinValue { get; init; }

        /// <summary>
        /// 判定上限（非数据链来源的模块自持结果填写；null = 未声明，上传通道输出空/0）
        /// </summary>
        public double? MaxValue { get; init; }

        /// <summary>
        /// 备注（服务器/报表的附加说明；伺服压机用步序名，其它模块可为 null）
        /// </summary>
        public string? Remark { get; init; }

        /// <summary>
        /// 该测试项耗时(ms)（模块自持结果填写；null = 未统计，上传通道输出 "0"）
        /// </summary>
        public double? ElapsedMs { get; init; }
    }

    /// <summary>
    /// 单节点执行结果（调试与中间曲线消费；含数据源与输出节点）。
    /// </summary>
    public sealed class NodeExecutionResult
    {
        /// <summary>
        /// 节点唯一标识
        /// </summary>
        public string NodeId { get; init; } = string.Empty;

        /// <summary>
        /// 节点名称
        /// </summary>
        public string Name { get; init; } = string.Empty;

        /// <summary>
        /// 节点类型
        /// </summary>
        public NodeKind Kind { get; init; }

        /// <summary>
        /// 工具唯一标识（数据源与内置测试项输出节点为 null）
        /// </summary>
        public string? ToolId { get; init; }

        /// <summary>
        /// 执行是否成功（计算层面）
        /// </summary>
        public bool IsSuccess { get; init; }

        /// <summary>
        /// 失败时的错误信息
        /// </summary>
        public string? Error { get; init; }

        /// <summary>
        /// 节点输出载荷（输出节点为其判定值；失败节点为 null）
        /// </summary>
        public NodeOutput? Output { get; init; }
    }
}
