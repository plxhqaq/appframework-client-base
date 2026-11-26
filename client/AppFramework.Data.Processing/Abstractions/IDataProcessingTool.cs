using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Abstractions
{
    /// <summary>
    /// 数据处理工具接口（插件契约）。
    /// 每个工具代表一种可复用的曲线/数值计算能力（滤波、统计、几何、拐点等），
    /// 通过 <see cref="ToolId"/> 在注册表中唯一标识，由 JSON 图定义按 Id 引用组装成数据链。
    /// 实现类应为无状态（线程安全），同一实例可被多个流程并行复用；
    /// 输入来自上游节点输出（<see cref="ToolExecutionContext.Inputs"/>），
    /// 分区归属由 <see cref="Category"/> 声明。
    /// </summary>
    public interface IDataProcessingTool
    {
        /// <summary>
        /// 工具唯一标识，如 "Filter.MovingAverage"、"Curve.InflectionPoint"
        /// </summary>
        string ToolId { get; }

        /// <summary>
        /// 显示名称（UI 可显示），如 "移动平均滤波"
        /// </summary>
        string DisplayName { get; }

        /// <summary>
        /// 工具说明（UI 可显示的功能描述）
        /// </summary>
        string Description { get; }

        /// <summary>
        /// 工具所属逻辑分区（输入适配器/算法处理/后处理输出），
        /// 编辑器据此分组展示并约束连线方向。
        /// </summary>
        ToolCategory Category { get; }

        /// <summary>
        /// 工具输出的数据类型（编辑时连线约束/端口显示用；运行时以实际载荷为准）。
        /// </summary>
        DataKind OutputKind { get; }

        /// <summary>
        /// 输入约束（允许的上游输出类型与最大上游数量）。
        /// 由工具代码自行声明，编辑器连线校验与图校验器统一读取本属性——
        /// 新增工具只需声明本属性即接入约束体系。
        /// </summary>
        ToolInputConstraint InputConstraint { get; }

        /// <summary>
        /// 按节点参数解析实际输出类型（缺省等于 <see cref="OutputKind"/>）。
        /// 输出类型随参数变化的工具（如区间统计按 statistic 输出点/值）覆写本方法；
        /// 编辑器类型推断与校验器统一读取本方法，<see cref="DataKind.Dynamic"/> 仅保留给
        /// 需按表达式内容静态分析的场景（如数学表达式工具）。
        /// </summary>
        /// <param name="parameters">该节点实例的参数（JSON 反序列化载荷：string/long/double 等）</param>
        /// <returns>解析后的输出数据类型</returns>
        DataKind ResolveOutputKind(IReadOnlyDictionary<string, object?> parameters) => OutputKind;

        /// <summary>
        /// 工具自带的参数描述符（插件工具随程序集分发元数据）；
        /// 返回空列表表示未提供（编辑器回退主程序静态参数目录或通用键值编辑）。
        /// </summary>
        IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors();

        /// <summary>
        /// 执行工具计算
        /// </summary>
        /// <param name="context">执行上下文（上游节点输出、本节点参数）</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>工具执行结果</returns>
        ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default);
    }
}
