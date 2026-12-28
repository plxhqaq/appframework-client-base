using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Expression;

namespace AppFramework.Data.Processing.Engine
{
    /// <summary>
    /// 节点输出类型推断（编辑时连线约束/端口显示用；运行时以实际载荷为准）。
    /// 数据源 → 曲线；输出 → 测试项结果；数据持久化 → 无输出（终点）；
    /// 工具按 <see cref="IDataProcessingTool.ResolveOutputKind"/> 声明（可随参数变化）；
    /// Dynamic（数学表达式）经 <see cref="MathExpressionAnalyzer"/> 静态分析按变量类型推导输出。
    /// </summary>
    public static class NodeTypeInference
    {
        /// <summary>递归深度上限（环保护；正常数据链深度远小于此）</summary>
        private const int MaxDepth = 16;

        /// <summary>
        /// 推断节点输出类型。
        /// </summary>
        /// <param name="node">目标节点</param>
        /// <param name="toolResolver">ToolId → 工具解析器（返回 null 表示未注册）</param>
        /// <param name="nodeResolver">节点名 → 图节点解析器（返回 null 表示不存在）</param>
        /// <returns>推断的输出类型；无法推断（未知工具/超深）为 None</returns>
        public static DataKind InferOutputKind(
            GraphNode node,
            Func<string?, IDataProcessingTool?> toolResolver,
            Func<string, GraphNode?> nodeResolver)
        {
            ArgumentNullException.ThrowIfNull(node);
            ArgumentNullException.ThrowIfNull(toolResolver);
            ArgumentNullException.ThrowIfNull(nodeResolver);

            return Infer(node, toolResolver, nodeResolver, depth: 0);
        }

        private static DataKind Infer(
            GraphNode node,
            Func<string?, IDataProcessingTool?> toolResolver,
            Func<string, GraphNode?> nodeResolver,
            int depth)
        {
            if (depth > MaxDepth)
            {
                return DataKind.None;
            }

            switch (node.Kind)
            {
                case NodeKind.Source:
                    // 数据源：旧档案/未声明 SourceKind 时回退曲线；标量源显式声明 Value
                    return node.SourceKind is DataKind.None or DataKind.Dynamic ? DataKind.Curve : node.SourceKind;

                case NodeKind.Output:
                    // 输出节点产出测试项结果（仅可连接数据持久化节点）
                    return DataKind.TestItem;

                case NodeKind.Persistence:
                    // 数据持久化节点为终点，无下游输出
                    return DataKind.None;

                default:
                    {
                        IDataProcessingTool? tool = string.IsNullOrWhiteSpace(node.ToolId)
                            ? null
                            : toolResolver(node.ToolId);
                        if (tool is null)
                        {
                            return DataKind.None;
                        }

                        // 工具声明式输出类型（默认等于 OutputKind；参数化输出类型由工具按节点参数解析）
                        DataKind declaredKind = tool.ResolveOutputKind(node.Parameters);
                        if (declaredKind != DataKind.Dynamic)
                        {
                            return declaredKind;
                        }

                        // Dynamic（数学表达式）：静态分析按变量类型推导输出类型（错误/空表达式回退值，保持旧行为）
                        string expression = node.Parameters.TryGetValue("expression", out object? expressionObj)
                            ? expressionObj?.ToString() ?? string.Empty
                            : string.Empty;
                        IReadOnlyDictionary<string, string> variableMap = MathExpressionTool.ParseVariableMap(
                            node.Parameters.TryGetValue("variables", out object? variablesObj) ? variablesObj : null);
                        IReadOnlyDictionary<string, string> variableAxes = MathExpressionTool.ParseVariableAxes(
                            node.Parameters.TryGetValue("variableAxes", out object? axesObj) ? axesObj : null);

                        List<ExpressionVariable> variables = [];
                        foreach (KeyValuePair<string, string> pair in variableMap)
                        {
                            GraphNode? upNode = nodeResolver(pair.Value);
                            DataKind upKind = upNode is null
                                ? DataKind.None
                                : Infer(upNode, toolResolver, nodeResolver, depth + 1);
                            variables.Add(new ExpressionVariable(
                                pair.Key,
                                upKind,
                                variableAxes.TryGetValue(pair.Key, out string? axis) ? axis : null));
                        }

                        ExpressionAnalysisResult analysis = MathExpressionAnalyzer.Analyze(expression, variables);
                        return analysis.Errors.Count == 0 && analysis.OutputKind != DataKind.None
                            ? analysis.OutputKind
                            : DataKind.Value;
                    }
            }
        }
    }
}
