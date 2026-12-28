using System.Text.Json.Serialization;

namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 数据链图定义（可 JSON 序列化，档案持久化载体）。
    /// 以有向无环图（DAG）组织处理逻辑：数据源（原始数据输入）→ 输入适配器 →
    /// 算法处理 → 后处理输出（测试项）；边由节点的 <see cref="GraphNode.InputIds"/>
    /// 前驱列表内嵌表达（单一事实源，无独立边列表）。
    /// 支持串并联：一个节点可依赖多个上游，一个上游可被多个下游引用。
    /// </summary>
    public sealed class ProcessingGraphDefinition : IJsonOnDeserialized
    {
        /// <summary>
        /// 当前配置格式版本。
        /// v2：查找类工具（坐标取值/坐标取值增强）的 <c>queryAxis</c> 改为「查询轴 = 目标值所在的轴」，
        /// 且不再接受 <c>range</c> 限定（区间限定只属区间统计类工具）。
        /// </summary>
        public const int CurrentVersion = 2;

        /// <summary>
        /// 配置格式版本（低于 <see cref="CurrentVersion"/> 的存量档案在反序列化后自动迁移）
        /// </summary>
        public int Version { get; set; } = CurrentVersion;

        /// <summary>
        /// 图节点列表（含数据源、输入适配器、算法、输出全部节点）
        /// </summary>
        public List<GraphNode> Nodes { get; set; } = [];

        /// <summary>
        /// 总等级来源输出节点 Id（由「输出管理」指定；null = 不输出总等级）。
        /// 取代旧的「等级优先级」隐式排序：来源唯一且显式，不会因多项同号而误取。
        /// </summary>
        public string? OverallLevelSourceId { get; set; }

        /// <summary>
        /// 总结果判定逻辑（只统计「启用且参与总结果判定」的输出项；参与集合也配在输出管理）
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public OverallJudgeLogic OverallJudgeLogic { get; set; } = OverallJudgeLogic.And;

        /// <summary>
        /// 版本迁移（STJ 反序列化后自动执行，幂等）：
        /// v1 的查找类节点用 <c>queryAxis</c> 表示「输出轴」（"X"=由Y查X），
        /// v2 起改为「查询轴」= 目标值所在轴（恰好相反）；v2 起查找工具也不再认 <c>range</c>。
        /// 不迁移会让已存档案的取值方向整体反过来。
        /// </summary>
        void IJsonOnDeserialized.OnDeserialized()
        {
            if (Version >= CurrentVersion)
            {
                return;
            }

            foreach (GraphNode node in Nodes ?? [])
            {
                // 缺字段的存量档案（Parameters/Nodes 为 null）直接跳过，不因迁移抛错
                if (node.Parameters is null
                    || node.ToolId is not ("Curve.Interpolate" or "Curve.CoordinateEnhanced"))
                {
                    continue;
                }

                if (node.Parameters.TryGetValue("queryAxis", out object? value) && value is string axis)
                {
                    node.Parameters["queryAxis"] = axis.Trim().ToUpperInvariant() switch
                    {
                        "X" => "Y",
                        "Y" => "X",
                        _ => axis
                    };
                }

                node.Parameters.Remove("range");
            }

            Version = CurrentVersion;
        }

        /// <summary>
        /// 创建默认空图：预置 Go/Back/Total 三个数据源节点
        /// （旧档案无 DataGraph 字段时反序列化落到此默认值）。
        /// </summary>
        public static ProcessingGraphDefinition CreateDefaultGraph()
        {
            ProcessingGraphDefinition graph = new();
            graph.Nodes.Add(new GraphNode
            {
                Id = "src1",
                Kind = NodeKind.Source,
                Name = "Go",
                InputKey = "Go",
                EditorX = 40,
                EditorY = 60
            });
            graph.Nodes.Add(new GraphNode
            {
                Id = "src2",
                Kind = NodeKind.Source,
                Name = "Back",
                InputKey = "Back",
                EditorX = 40,
                EditorY = 200
            });
            graph.Nodes.Add(new GraphNode
            {
                Id = "src3",
                Kind = NodeKind.Source,
                Name = "Total",
                InputKey = "Total",
                EditorX = 40,
                EditorY = 340
            });
            return graph;
        }
    }

    /// <summary>
    /// 图节点类型（对应工具逻辑分区 + 数据源根节点）。
    /// 枚举值是档案序列化的稳定键（按名存储，但不得重排既有成员）；
    /// 执行层次见引擎的 LayerRank 映射，与本枚举值无关。
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum NodeKind
    {
        /// <summary>数据源（原始数据输入根节点，绑定输入键 Go/Back/Total）</summary>
        Source = 0,

        /// <summary>输入适配器节点（滤波等初步处理，可串并联）</summary>
        InputAdapter = 1,

        /// <summary>算法处理节点（计算数值/点集，可串并联、可依赖上游结果）</summary>
        Algorithm = 2,

        /// <summary>数据校正节点（值/点/曲线校正，单上游单下游）</summary>
        Correction = 3,

        /// <summary>后处理输出节点（测试项：筛选判定 + OK/NG + 等级 + 输出）</summary>
        Output = 4,

        /// <summary>数据持久化节点（终点节点：收集上游输出用于保存，不向下游产出数据）</summary>
        Persistence = 5,

        /// <summary>后处理输出节点（界面显示类处理：当前为曲线输出，颜色/是否显示到界面，曲线穿透到下游）</summary>
        PostOutput = 6
    }

    /// <summary>
    /// 输出节点的判定轴选择：上游算法输出点集时，用点的哪个轴参与判定
    /// （对标老程序 CoordinateType 的 X/Y 取值语义）。
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum JudgeAxis
    {
        /// <summary>用点的 X 坐标判定</summary>
        X = 1,

        /// <summary>用点的 Y 坐标判定</summary>
        Y = 2,

        /// <summary>用点的 X 与 Y 组合判定（各自范围均须满足）</summary>
        XAndY = 3
    }

    /// <summary>
    /// 输出节点的输出轴选择：上游为点类型时选择输出哪些坐标轴
    /// （单独 X / 单独 Y / X 和 Y 同时输出；None 供结果对象表达“非点输出”）。
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum OutputAxis
    {
        /// <summary>无坐标输出（结果对象内部表示非点输出；节点配置不暴露）</summary>
        None = 0,

        /// <summary>仅输出 X 坐标</summary>
        X = 1,

        /// <summary>仅输出 Y 坐标</summary>
        Y = 2,

        /// <summary>同时输出 X 与 Y 坐标（两者补偿独立设置）</summary>
        XAndY = 3
    }

    /// <summary>
    /// XAndY 组合判定时的分级基准轴：选择以哪个轴（补偿后）的值参与分级。
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LevelAxis
    {
        /// <summary>以 X 轴的值分级</summary>
        X = 1,

        /// <summary>以 Y 轴的值分级</summary>
        Y = 2
    }

    /// <summary>
    /// 输出节点的判定口径（对标老程序 <c>ArchiveHelp.flag</c> 的三种来源）。
    /// 新程序默认按范围判；从老档案导入时按测试类型显式标注，保证导出结果与老程序逐项一致。
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum OutputJudgeMode
    {
        /// <summary>按判定范围判：范围为空 = 未判定（界面「-」、导出 N/A、不影响总结果）</summary>
        Range = 0,

        /// <summary>
        /// 算法产出即通过：对标老程序拐点/极值类（flag 恒 true、等级恒空），
        /// 其区间只是搜索范围，不能当判定范围用
        /// </summary>
        AlgorithmOk = 1,

        /// <summary>
        /// 按判定范围判，范围为空恒不通过：对标老程序 <c>IsValueInRange</c> 对空串返回 false
        /// （如 XByY 类角度范围为空 → NG）；不能降级成「不判定」，否则老程序 NG 会变成 N/A
        /// </summary>
        RangeRequired = 2
    }

    /// <summary>
    /// 总结果判定逻辑（作用于「参与总结果判定」的输出项集合）。
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum OverallJudgeLogic
    {
        /// <summary>与：参与项全部计算成功且判定 OK，总结果才 OK</summary>
        And = 0,

        /// <summary>或：参与项任一计算成功且判定 OK，总结果即 OK</summary>
        Or = 1
    }

    /// <summary>
    /// 节点输出数据载荷类型（编辑时连线约束与端口提示；运行时以实际载荷为准）。
    /// Dynamic 仅工具静态声明用（如数学表达式输出随变量类型变化）。
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum DataKind
    {
        /// <summary>未知/未配置</summary>
        None = 0,

        /// <summary>标量值</summary>
        Value = 1,

        /// <summary>曲线（X/Y 等长数组）</summary>
        Curve = 2,

        /// <summary>点集（有限个特征点）</summary>
        Points = 3,

        /// <summary>随上游变量类型动态决定（编辑时需递归推断）</summary>
        Dynamic = 4,

        /// <summary>字符串（文本处理/转换类工具输出，如数学表达式的 tostring/字符串结果）</summary>
        String = 5,

        /// <summary>测试项结果（输出节点输出端口类型；下游仅允许连接数据持久化节点）</summary>
        TestItem = 6
    }

    /// <summary>
    /// 图节点定义。输入适配器/算法节点引用工具（ToolId）执行计算；
    /// 输出节点即一条测试项（对标老程序 TestParamsModel），
    /// 自带名称、判定、等级、补偿、启停字段，ToolId 可空表示内置测试项输出。
    /// </summary>
    public sealed class GraphNode
    {
        /// <summary>
        /// 节点唯一标识（编辑器生成，如 "n1"、"n2"；JSON 内引用键）
        /// </summary>
        public string Id { get; set; } = string.Empty;

        /// <summary>
        /// 节点类型
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public NodeKind Kind { get; set; } = NodeKind.Algorithm;

        /// <summary>
        /// 节点名称（图内唯一；上游节点名可作为表达式变量引用键；
        /// 输出节点的名称即前端显示的测试项名称）
        /// </summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>
        /// 工具唯一标识（注册表 ToolId）；数据源节点与内置测试项输出节点为 null
        /// </summary>
        public string? ToolId { get; set; }

        /// <summary>
        /// 数据源节点绑定的输入曲线键（"Go"/"Back"/"Total"；其他节点为 null）
        /// </summary>
        public string? InputKey { get; set; }

        /// <summary>
        /// 数据源节点产出类型（仅 Source 节点有效）：Curve=曲线（旧档案缺省/None 回退）；
        /// Value=标量稳态值（伺服压机 MaxPressure/FinalPressure 等）。
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public DataKind SourceKind { get; set; }

        /// <summary>
        /// 直接上游节点 Id 列表（即入边；多个上游表示并联汇聚）
        /// </summary>
        public List<string> InputIds { get; set; } = [];

        /// <summary>
        /// 工具参数（与具体工具约定的 JSON 键值对）
        /// </summary>
        public Dictionary<string, object?> Parameters { get; set; } = [];

        /// <summary>
        /// 是否启用该节点。关闭后的完整语义（引擎与校验器共用 <see cref="Engine.GraphEffectiveView"/> 同一口径）：
        /// ① 本节点不参与执行，其自身配置错误也不再让整图判非法；
        /// ② 指向本节点的连线视为断开，下游收不到这一路输入；下游若因此失去全部输入，
        ///   也随本节点一并退出执行（编辑器给非阻塞提示，不把整图判成非法）；
        /// ③ 输出节点关闭即该测试项不判定、不产出、不在工位占位，也不计入总结果与总等级；
        /// ④ 例外—数据校正节点：校正工具只起校正作用，关闭 = 不校正，上游载荷原样交给下一环，
        ///    不从有效图剔除、不报断流提示（口径见 GraphEffectiveView.IsPassThrough）。
        /// </summary>
        public bool Enabled { get; set; } = true;

        /// <summary>
        /// 编辑器画布 X 坐标（持久化，重开档案保持布局）
        /// </summary>
        public double EditorX { get; set; }

        /// <summary>
        /// 编辑器画布 Y 坐标（持久化，重开档案保持布局）
        /// </summary>
        public double EditorY { get; set; }

        // ===== 输出节点（测试项）专有字段（对标老程序 TestParamsModel）=====

        /// <summary>
        /// 判定轴：上游算法输出点集时，用点的 X 还是 Y 参与判定（默认 Y）
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public JudgeAxis JudgeAxis { get; set; } = JudgeAxis.Y;

        /// <summary>
        /// 判定范围字符串，如 "[0.5,1.2];[2,3]"；为空表示不判定（仅计算/显示）
        /// </summary>
        public string? JudgeRange { get; set; }

        /// <summary>
        /// 分级规则列表（按 SortNumber 逐级匹配，命中即定级）
        /// </summary>
        public List<LevelRule> Levels { get; set; } = [];

        /// <summary>
        /// 是否参与总结果判定（默认参与；与/或逻辑和参与集合都在画布「输出管理」里统一设置，
        /// 节点编辑页不再提供该开关；禁用的输出项天然不参与）
        /// </summary>
        public bool ParticipateInOverallJudge { get; set; } = true;

        /// <summary>
        /// 是否在结果列表隐藏显示（计算但不显示；对标老程序 IsHidden）
        /// </summary>
        public bool IsHidden { get; set; }

        /// <summary>
        /// 点输出 X 命名（空→显示"X"；仅点类型输出有意义）
        /// </summary>
        public string? XLabel { get; set; }

        /// <summary>
        /// 点输出 Y 命名（空→显示"Y"；仅点类型输出有意义）
        /// </summary>
        public string? YLabel { get; set; }

        /// <summary>
        /// 值输出命名（空→显示通用值名；仅值类型输出有意义）
        /// </summary>
        public string? ValueLabel { get; set; }

        /// <summary>
        /// XAndY 组合判定时的 Y 轴范围字符串（如 "[0.5,1.2]"；空表示 Y 不限制）
        /// </summary>
        public string? JudgeRangeY { get; set; }

        /// <summary>
        /// 输出轴（上游为点类型时生效）：单独 X / 单独 Y / X 和 Y 同时输出（默认 XAndY 保持两行显示）
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public OutputAxis OutputAxis { get; set; } = OutputAxis.XAndY;

        /// <summary>
        /// 图表标点显示（上游为点类型时生效；false=不显示标点）
        /// </summary>
        public bool MarkerVisible { get; set; } = true;

        /// <summary>
        /// 图表标注是否显示文字（上游为点类型时生效；false=仅显示标点）
        /// </summary>
        public bool MarkerShowLabel { get; set; } = true;

        /// <summary>
        /// 图表标点颜色（"#RRGGBB"；上游为点类型时生效；空=按判定结果自动 OK 绿/NG 红）
        /// </summary>
        public string? MarkerColor { get; set; }

        /// <summary>
        /// 图表标注文字颜色（"#RRGGBB"；上游为点类型时生效；空=跟随标点颜色）
        /// </summary>
        public string? MarkerLabelColor { get; set; }

        /// <summary>
        /// XAndY 组合判定时的分级基准轴（默认 X）
        /// </summary>
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public LevelAxis LevelAxis { get; set; } = LevelAxis.X;

        /// <summary>
        /// 输出项排序号（测试项界面显示与结果保存顺序；小号在前，同号保持定义顺序）
        /// </summary>
        public int SortNumber { get; set; }

        /// <summary>
        /// 是否计算项（对标老程序 CalculateTestParams；仅输出节点有意义）。
        /// 老结构汇总 CSV 据此给列名加「计算值」后缀：<c>{名}荷重计算值 / {名}角度计算值</c>，
        /// 测量项则为 <c>{名}荷重 / {名}角度</c>。默认不落盘（false 省略），保持普通节点 JSON 不变。
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsCalculatedItem { get; set; }

        /// <summary>
        /// 判定口径（默认 <see cref="OutputJudgeMode.Range"/>；老档案导入时按测试类型标注）。
        /// 默认值不落盘，保持普通节点 JSON 不变。
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public OutputJudgeMode JudgeMode { get; set; }
    }

    /// <summary>
    /// 分级规则（对应旧档案 LevelSettingModel）。
    /// </summary>
    public sealed class LevelRule
    {
        /// <summary>
        /// 等级名称
        /// </summary>
        public string LevelName { get; set; } = string.Empty;

        /// <summary>
        /// 该等级的判定范围字符串，如 "[0.5,1.2]"
        /// </summary>
        public string JudgeRange { get; set; } = string.Empty;

        /// <summary>
        /// 排序号（按升序逐级匹配）
        /// </summary>
        public int SortNumber { get; set; }

        /// <summary>
        /// 等级显示颜色（"#RRGGBB"）
        /// </summary>
        public string Color { get; set; } = "#000000";

        /// <summary>
        /// 等级背景显示颜色（"#RRGGBB"；空=未设置，总等级色块/测试项等级列回退透明底）
        /// </summary>
        public string BackgroundColor { get; set; } = string.Empty;
    }
}
