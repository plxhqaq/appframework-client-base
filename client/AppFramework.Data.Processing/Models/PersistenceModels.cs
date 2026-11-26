namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 持久化请求（数据持久化工具的输出载荷）。
    /// 记录数据持久化节点收集到的全部上游输出条目，图引擎在数据持久化节点执行后
    /// 回填节点标识并汇总到 <see cref="GraphExecutionResult.PersistenceRequests"/>，
    /// 供外部保存链路（实时存盘/数据库存档）消费。
    /// </summary>
    public sealed class PersistenceRequest
    {
        /// <summary>
        /// 数据持久化节点唯一标识（引擎回填）
        /// </summary>
        public string NodeId { get; set; } = string.Empty;

        /// <summary>
        /// 数据持久化节点名称（引擎回填）
        /// </summary>
        public string NodeName { get; set; } = string.Empty;

        /// <summary>
        /// 是否保存工位截图（工具参数 saveScreenshot；控制保存链路是否采集图表/面板截图）
        /// </summary>
        public bool SaveScreenshot { get; set; }

        /// <summary>
        /// 持久化条目列表（逐上游节点、按实际载荷自动转换生成）
        /// </summary>
        public List<PersistenceEntry> Entries { get; set; } = [];
    }

    /// <summary>
    /// 持久化条目（单个上游节点输出载荷的存储形式）。
    /// 由数据持久化工具按上游实际载荷自动装配：曲线/点集/数值/字符串/测试项结果。
    /// </summary>
    public sealed class PersistenceEntry
    {
        /// <summary>
        /// 来源节点名（同一上游携带多种载荷时按类型后缀消歧，如“滤波(曲线)”）
        /// </summary>
        public string SourceName { get; set; } = string.Empty;

        /// <summary>
        /// 条目数据类型（决定保存链路的落盘形式与预览页签归属）
        /// </summary>
        public DataKind Kind { get; set; }

        /// <summary>
        /// 曲线载荷（Kind=Curve；保存为曲线数据 CSV）
        /// </summary>
        public CurveData? Curve { get; set; }

        /// <summary>
        /// 是否输出到「数据图片合成」xlsx（Kind=Curve；旧记录无此标记 = false 不含曲线区）
        /// </summary>
        public bool ExportToXlsx { get; set; }

        /// <summary>
        /// 点集载荷（Kind=Points；保存为点数据 CSV）
        /// </summary>
        public IReadOnlyList<CurvePoint>? Points { get; set; }

        /// <summary>
        /// 数值载荷（Kind=Value；保存到数值数据表）
        /// </summary>
        public double? Value { get; set; }

        /// <summary>
        /// 字符串载荷（Kind=String；保存到数值数据表“字符串”行）
        /// </summary>
        public string? StringValue { get; set; }

        /// <summary>
        /// 测试项结果载荷（Kind=TestItem；输出节点连入持久化时携带的完整结果）
        /// </summary>
        public TestItemResult? TestItem { get; set; }
    }
}
