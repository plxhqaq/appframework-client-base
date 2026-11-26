namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 曲线显示请求（后处理输出分区的「曲线输出」工具载荷）。
    /// 记录曲线输出节点决定的界面显示参数（颜色 + 是否显示），图引擎在曲线输出节点执行后
    /// 回填节点标识并汇总到 <see cref="GraphExecutionResult.CurveDisplayRequests"/>，
    /// 供工位界面图表刷新显示消费。
    /// 与 <see cref="PersistenceRequest"/> 是两条独立通道：本通道只管“显示到界面”，
    /// 数据保存（曲线落盘/输出 xlsx）仍由数据持久化节点负责。
    /// </summary>
    public sealed class CurveDisplayRequest
    {
        /// <summary>
        /// 曲线输出节点唯一标识（引擎回填）
        /// </summary>
        public string NodeId { get; set; } = string.Empty;

        /// <summary>
        /// 曲线输出节点名称（引擎回填）
        /// </summary>
        public string NodeName { get; set; } = string.Empty;

        /// <summary>
        /// 曲线显示条目列表（本节点收集的每条上游曲线一项）
        /// </summary>
        public List<CurveDisplayEntry> Entries { get; set; } = [];

        /// <summary>
        /// 是否启用包络判定（曲线输出工具 judgeMode≠Off 时为 true；false=旧行为，仅显示不参与总结果）
        /// </summary>
        public bool JudgeEnabled { get; set; }

        /// <summary>
        /// 包络判定结论（全部点在包络带内为 true；未启用判定时无意义）
        /// </summary>
        public bool IsOk { get; set; } = true;

        /// <summary>
        /// 包络判定配置/求值错误信息（配置非法时非空，此时视为 NG；正常判定为 null）
        /// </summary>
        public string? Error { get; set; }
    }

    /// <summary>
    /// 曲线显示条目（单条曲线的界面显示形式）。
    /// 由曲线输出工具按上游曲线载荷装配；曲线数据同时透传给下游，
    /// 故本条目携带的 <see cref="Curve"/> 与节点输出是同一份引用。
    /// </summary>
    public sealed class CurveDisplayEntry
    {
        /// <summary>
        /// 图例名称（取本曲线输出节点名，而非上游节点名）
        /// </summary>
        public string SourceName { get; set; } = string.Empty;

        /// <summary>
        /// 曲线载荷（无上游曲线时为 null，界面跳过该条目）
        /// </summary>
        public CurveData? Curve { get; set; }

        /// <summary>
        /// 曲线显示颜色（"#RRGGBB"；已由工具规范化为图表控件可解析格式）
        /// </summary>
        public string? Color { get; set; }

        /// <summary>
        /// 是否在界面图表显示（false = 仅参与下游处理，不进图表）
        /// </summary>
        public bool ShowOnChart { get; set; }

        /// <summary>
        /// 包络显示载荷（showEnvelope=true 且已装配包络时非空；界面据此以虚线叠加上下限）。
        /// </summary>
        public EnvelopeDisplay? Envelope { get; set; }
    }

    /// <summary>
    /// 包络显示载荷（由曲线输出工具按包络规格采样而成，仅供界面绘制，不参与判定）。
    /// 上/下限折线点已按采样 X 展开；<see cref="Color"/> 已经工具规范化为图表可解析格式。
    /// </summary>
    public sealed class EnvelopeDisplay
    {
        /// <summary>上限折线 X 点列</summary>
        public double[] UpperX { get; set; } = [];

        /// <summary>上限折线 Y 点列</summary>
        public double[] UpperY { get; set; } = [];

        /// <summary>下限折线 X 点列</summary>
        public double[] LowerX { get; set; } = [];

        /// <summary>下限折线 Y 点列</summary>
        public double[] LowerY { get; set; } = [];

        /// <summary>包络线颜色（规范化后）</summary>
        public string? Color { get; set; }
    }
}
