namespace AppFramework.Data.Processing.Abstractions
{
    /// <summary>
    /// 数据处理工具的逻辑分区。
    /// 数据链图按 "输入适配器 → 算法处理 → 后处理输出 → 数据持久化" 四个分区组织，
    /// 工具通过 <see cref="IDataProcessingTool.Category"/> 声明所属分区，
    /// 引擎与编辑器据此约束节点连接方向（分区规则见 GraphValidator）。
    /// </summary>
    public enum ToolCategory
    {
        /// <summary>
        /// 输入适配器：对原始输入数据做初步处理（如滤波、曲线裁剪）后传递给后续工具。
        /// 可串并联；上游仅允许 数据源/输入适配器。
        /// </summary>
        InputAdapter = 0,

        /// <summary>
        /// 算法处理：通过内置算法计算结果（数值或点集）传递给后续工具。
        /// 可串并联，可依赖上游工具的计算结果；上游允许 数据源/输入适配器/算法。
        /// </summary>
        Algorithm = 1,

        /// <summary>
        /// 数据校正：对上游数据（值/点/曲线）应用校正后传递给后续工具。
        /// 可选分区；上游/下游各仅允许一个节点。
        /// </summary>
        Correction = 2,

        /// <summary>
        /// 后处理输出：界面显示类处理分区（当前为曲线输出：确定图例名/颜色/是否显示到界面），
        /// 处理后的载荷穿透给下游。位于算法之后、可串到测试项输出与数据持久化；
        /// 可串并联，上游允许 数据源/输入适配器/算法/数据校正/后处理输出。
        /// </summary>
        Output = 3,

        /// <summary>
        /// 数据持久化：数据链终点分区，收集所需上游节点的输出用于数据保存
        /// （可多上游、不限输入类型；无出边）。
        /// </summary>
        Persistence = 4
    }
}
