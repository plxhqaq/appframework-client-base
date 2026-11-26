namespace AppFramework.Data.Processing.Models
{
    /// <summary>
    /// 工具执行上下文。
    /// 由图引擎在执行每个节点时构造：
    /// - <see cref="Inputs"/>：直接上游节点的输出（按节点 InputIds 顺序对齐）
    /// - <see cref="InputNames"/>：对应上游节点名（表达式工具按名引用上游输出值）
    /// - <see cref="Parameters"/>：当前节点的工具参数（来自 JSON 图定义）
    /// - <see cref="NodeName"/>：当前节点（工具实例）名称（曲线持久化等工具据此命名输出）
    /// </summary>
    public sealed class ToolExecutionContext
    {
        /// <summary>
        /// 直接上游节点输出（按节点 InputIds 顺序；数据源节点产出曲线型输出）
        /// </summary>
        public IReadOnlyList<NodeOutput> Inputs { get; }

        /// <summary>
        /// 上游节点名列表（与 <see cref="Inputs"/> 同序对齐；表达式变量映射的引用键）
        /// </summary>
        public IReadOnlyList<string> InputNames { get; }

        /// <summary>
        /// 当前节点的工具参数（JSON 键值对）
        /// </summary>
        public IReadOnlyDictionary<string, object?> Parameters { get; }

        /// <summary>
        /// 当前节点（工具实例）名称（引擎构造时回填）
        /// </summary>
        public string NodeName { get; }

        /// <summary>
        /// 创建执行上下文
        /// </summary>
        /// <param name="inputs">上游节点输出（按 InputIds 顺序）</param>
        /// <param name="inputNames">上游节点名（与 inputs 同序）</param>
        /// <param name="parameters">工具参数</param>
        /// <param name="nodeName">当前节点（工具实例）名称</param>
        public ToolExecutionContext(
            IReadOnlyList<NodeOutput> inputs,
            IReadOnlyList<string> inputNames,
            IReadOnlyDictionary<string, object?> parameters,
            string nodeName = "")
        {
            Inputs = inputs ?? [];
            InputNames = inputNames ?? [];
            Parameters = parameters ?? new Dictionary<string, object?>();
            NodeName = nodeName ?? string.Empty;
        }

        /// <summary>
        /// 取第一个曲线型输入（多数工具的唯一输入；数据源/滤波节点的输出）
        /// </summary>
        /// <returns>输入曲线；无曲线型输入时为 null</returns>
        public CurveData? GetPrimaryCurve()
        {
            foreach (NodeOutput input in Inputs)
            {
                if (input.Curve is not null)
                {
                    return input.Curve;
                }
            }

            return null;
        }

        /// <summary>
        /// 取指定序号上游输入的曲线
        /// </summary>
        /// <param name="index">输入序号（InputIds 顺序）</param>
        /// <returns>输入曲线；序号越界或该输入非曲线型时为 null</returns>
        public CurveData? GetInputCurve(int index)
        {
            return index >= 0 && index < Inputs.Count ? Inputs[index].Curve : null;
        }

        /// <summary>
        /// 按上游节点名取其主输出值（表达式工具变量求值用）
        /// </summary>
        /// <param name="name">上游节点名</param>
        /// <returns>该上游的主输出值；无此上游或其无值时为 null</returns>
        public double? GetInputValue(string name)
        {
            for (int i = 0; i < InputNames.Count && i < Inputs.Count; i++)
            {
                if (string.Equals(InputNames[i], name, StringComparison.Ordinal))
                {
                    return Inputs[i].Value;
                }
            }

            return null;
        }

        /// <summary>
        /// 按上游节点名取其完整输出载荷（表达式工具类型感知求值用：曲线/点/值分支判断）
        /// </summary>
        /// <param name="name">上游节点名</param>
        /// <returns>该上游的输出载荷；无此上游时为 null</returns>
        public NodeOutput? GetInput(string name)
        {
            for (int i = 0; i < InputNames.Count && i < Inputs.Count; i++)
            {
                if (string.Equals(InputNames[i], name, StringComparison.Ordinal))
                {
                    return Inputs[i];
                }
            }

            return null;
        }
    }
}
