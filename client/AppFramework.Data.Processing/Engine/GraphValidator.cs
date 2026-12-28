using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Engine
{
    /// <summary>
    /// 带归属的校验条目：<c>NodeId = null</c> 表示无法归到单个节点的图级错误（循环依赖、节点 Id 为空/重复），
    /// 其余条目由编辑器分发到对应节点的「异常」徽标、悬浮卡异常行与节点编辑窗诊断区。
    /// </summary>
    /// <param name="NodeId">出错节点 Id（null = 图级错误）</param>
    /// <param name="Message">错误文案</param>
    public sealed record GraphValidationError(string? NodeId, string Message);

    /// <summary>
    /// 图定义校验器。
    /// 编辑器实时调用（连线拒绝、错误面板）与引擎执行前强制调用（防手工编辑 JSON 绕过分区规则）。
    /// 返回错误消息列表（空列表 = 合法）。
    /// </summary>
    public static class GraphValidator
    {
        /// <summary>后处理输出允许的上游输出类型（编辑器连线与校验器共用，单一事实源）</summary>
        public static IReadOnlyList<DataKind> OutputAllowedInputKinds { get; } =
            [DataKind.Value, DataKind.Points, DataKind.String];

        /// <summary>后处理输出允许的最大上游数量（编辑器连线与校验器共用）</summary>
        public const int OutputMaxInputCount = 1;

        /// <summary>
        /// 校验图定义（兼容入口，不含类型输入约束）：节点 Id 唯一、InputIds 引用存在、无环、分区连线规则、输出节点名称唯一。
        /// </summary>
        /// <param name="graph">图定义</param>
        /// <returns>错误消息列表（空列表 = 合法；空图视为合法）</returns>
        public static IReadOnlyList<string> Validate(ProcessingGraphDefinition? graph)
        {
            return Validate(graph, toolResolver: null);
        }

        /// <summary>
        /// 校验图定义（含输入约束）：在基础规则之上，对每个工具节点/输出节点执行
        /// 未注册工具检查、上游数量检查、输入类型检查与必需输入类型检查（约束来自
        /// <see cref="IDataProcessingTool.InputConstraint"/> 或输出节点固定约束，
        /// 上游类型经 <see cref="NodeTypeInference"/> 递归推断）。
        /// </summary>
        /// <param name="graph">图定义</param>
        /// <param name="toolResolver">ToolId → 工具解析器（null 时跳过类型约束）</param>
        /// <returns>错误消息列表（空列表 = 合法；空图视为合法）</returns>
        public static IReadOnlyList<string> Validate(ProcessingGraphDefinition? graph, Func<string?, IDataProcessingTool?>? toolResolver)
        {
            return [.. ValidateDetailed(graph, toolResolver).Select(error => error.Message)];
        }

        /// <summary>
        /// 校验图定义（含输入约束）并给出每条错误的归属节点：在基础规则之上，对每个工具节点/输出节点执行
        /// 未注册工具检查、上游数量检查、输入类型检查与必需输入类型检查（约束来自
        /// <see cref="IDataProcessingTool.InputConstraint"/> 或输出节点固定约束，
        /// 上游类型经 <see cref="NodeTypeInference"/> 递归推断）。
        /// </summary>
        /// <param name="graph">图定义</param>
        /// <param name="toolResolver">ToolId → 工具解析器（null 时跳过类型约束）</param>
        /// <returns>带归属的错误列表（空列表 = 合法；空图视为合法）</returns>
        public static IReadOnlyList<GraphValidationError> ValidateDetailed(ProcessingGraphDefinition? graph, Func<string?, IDataProcessingTool?>? toolResolver)
        {
            List<GraphValidationError> errors = [];

            if (graph is null || graph.Nodes.Count == 0)
            {
                return errors;
            }

            // 节点 Id 唯一性
            Dictionary<string, GraphNode> nodesById = new(StringComparer.Ordinal);
            foreach (GraphNode node in graph.Nodes)
            {
                if (string.IsNullOrWhiteSpace(node.Id))
                {
                    // 图级：Id 本身就是坏的，归到「某个节点」没有意义（也定位不到画布上的哪一项）
                    errors.Add(new(null, LanguageManager.Instance["EXC_EmptyNodeId"]));
                }
                else if (!nodesById.TryAdd(node.Id, node))
                {
                    // 图级：重复 Id 跨两个节点，归给任一方都会让另一方静默漏报
                    errors.Add(new(null, string.Format(LanguageManager.Instance["EXC_DuplicateNodeId"], node.Id)));
                }
            }

            // 有效图口径（与引擎共用 GraphEffectiveView）：禁用节点整体不校验——它既不执行，
            // 其自身配置错误就不该让整图判非法（这是「启用属性看不出如何作用」的最大来源）；
            // 指向禁用上游的连线按「断开」处理，不再算入边，改由 CollectDisabledNotices 给非阻塞提示。
            // 入边全部断开的节点连同其下游一并退出有效图，因此不再报「至少需要一个上游」把整图拖成非法
            // （禁用一条曲线的源头导致其他完全独立链路也不执行，即由此引起）
            (List<GraphNode> activeNodes, Dictionary<string, List<string>> effectiveInputs) = GraphEffectiveView.Resolve(graph);
            Dictionary<string, GraphNode> activeById = activeNodes.ToDictionary(n => n.Id, StringComparer.Ordinal);

            // InputIds 引用存在性（只看启用节点；引用图中根本不存在的 Id 属数据完整性问题，照旧报错）
            // + 分区连线规则（仅统计有效入边）
            foreach (GraphNode node in activeNodes)
            {
                foreach (string inputId in node.InputIds)
                {
                    if (!nodesById.TryGetValue(inputId, out GraphNode? upstream))
                    {
                        errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_NodeRefNonExistUpstream"], node.Name, node.Id, inputId)));
                        continue;
                    }

                    if (!upstream.Enabled && !GraphEffectiveView.IsPassThrough(upstream))
                    {
                        continue; // 上游已禁用：该路连线不生效（提示另走 CollectDisabledNotices）
                    }

                    if (!IsConnectionAllowed(upstream.Kind, node.Kind))
                    {
                        errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_IllegalConnection"], DescribeKind(upstream.Kind), upstream.Name, DescribeKind(node.Kind), node.Name)));
                    }
                }
            }

            // 循环依赖检测（DFS；只在有效图上跑——经禁用节点的环不会真的成环）
            if (HasCycle(activeNodes, activeById))
            {
                // 图级：环跨多个节点，无法归到单个节点
                errors.Add(new(null, LanguageManager.Instance["EXC_CircularDependency"]));
            }

            // 输出节点（测试项）名称唯一性（仅启用的输出项会产出结果）
            HashSet<string> outputNames = new(StringComparer.Ordinal);
            foreach (GraphNode node in activeNodes.Where(n => n.Kind == NodeKind.Output))
            {
                if (string.IsNullOrWhiteSpace(node.Name))
                {
                    errors.Add(new(node.Id, LanguageManager.Instance["EXC_UnnamedOutputNode"]));
                }
                else if (!outputNames.Add(node.Name))
                {
                    errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_DuplicateTestItemName"], node.Name)));
                }
            }

            // 校正节点下游唯一性（一个校正工具只能有一个下游节点；禁用边不计）
            Dictionary<string, HashSet<string>> downstreamById = new(StringComparer.Ordinal);
            foreach (GraphNode node in activeNodes)
            {
                foreach (string inputId in effectiveInputs[node.Id])
                {
                    if (!activeById.ContainsKey(inputId))
                    {
                        continue; // 引用错误已在上文报告
                    }

                    if (!downstreamById.TryGetValue(inputId, out HashSet<string>? downstream))
                    {
                        downstream = new HashSet<string>(StringComparer.Ordinal);
                        downstreamById[inputId] = downstream;
                    }

                    // HashSet 天然去重（手工编辑 JSON 可能重复引用同一上游）
                    downstream.Add(node.Id);
                }
            }

            foreach (GraphNode node in activeNodes.Where(n => n.Kind == NodeKind.Correction))
            {
                if (downstreamById.TryGetValue(node.Id, out HashSet<string>? downstream) && downstream.Count > 1)
                {
                    errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_CorrectionMultiDownstream"], node.Name)));
                }
            }

            // 输入约束校验（工具声明式约束 + 输出节点固定约束）：
            // 未注册工具、上游数量超限、上游输出类型不符（均只看启用节点与有效入边）
            if (toolResolver is not null)
            {
                foreach (GraphNode node in activeNodes)
                {
                    // 禁用的校正/滤波节点只是「不校正/不滤波」（直通，见 GraphEffectiveView.IsPassThrough）：
                    // 它自己不执行，配置错误（缺文件/参数越界）不该把整图拖成非法
                    if (GraphEffectiveView.IsPassThrough(node))
                    {
                        continue;
                    }

                    List<string> inputs = effectiveInputs[node.Id];
                    string displayName;
                    IReadOnlyCollection<DataKind>? allowedKinds;
                    IReadOnlyCollection<DataKind>? requiredKinds;
                    int maxUpstreamCount;

                    if (node.Kind == NodeKind.Output)
                    {
                        displayName = string.Format(LanguageManager.Instance["EXC_OutputItemQuote"], node.Name);
                        allowedKinds = OutputAllowedInputKinds;
                        requiredKinds = null;
                        maxUpstreamCount = OutputMaxInputCount;
                    }
                    else if (node.Kind is NodeKind.InputAdapter or NodeKind.Algorithm or NodeKind.Correction
                        or NodeKind.PostOutput or NodeKind.Persistence)
                    {
                        IDataProcessingTool? tool = string.IsNullOrWhiteSpace(node.ToolId)
                            ? null
                            : toolResolver(node.ToolId);
                        if (tool is null)
                        {
                            // 未注册工具（如已删除工具的历史节点）
                            if (!string.IsNullOrWhiteSpace(node.ToolId))
                            {
                                errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_ToolNotRegistered"], node.Name, node.ToolId)));
                            }

                            continue;
                        }

                        displayName = $"“{node.Name}”";
                        allowedKinds = tool.InputConstraint.AllowedKinds;
                        requiredKinds = tool.InputConstraint.RequiredKinds;
                        maxUpstreamCount = tool.InputConstraint.MaxUpstreamCount;
                    }
                    else
                    {
                        continue; // 数据源无输入约束
                    }

                    // 上游数量检查（有效入边数；禁用上游那一路已按断开处理）
                    if (maxUpstreamCount > 0 && inputs.Count > maxUpstreamCount)
                    {
                        errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_UpstreamExceeded"], displayName, maxUpstreamCount)));
                    }

                    // 数据持久化/后处理输出节点至少需要一个上游（无输入则无内容可存/无可显示曲线）。
                    // 入边全部指向禁用上游的节点已由有效图剔除，不会走到这里
                    if (node.Kind is NodeKind.Persistence or NodeKind.PostOutput && inputs.Count < 1)
                    {
                        errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_NeedUpstream"], displayName)));
                    }

                    // 输入类型检查
                    if (allowedKinds is not null)
                    {
                        foreach (string inputId in inputs)
                        {
                            if (!activeById.TryGetValue(inputId, out GraphNode? upstream))
                            {
                                continue; // 引用错误已在上文报告
                            }

                            DataKind upstreamKind = NodeTypeInference.InferOutputKind(
                                upstream, toolResolver, name => FindNodeByName(graph, name));
                            if (!allowedKinds.Contains(upstreamKind))
                            {
                                errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_InputTypeMismatch"], displayName, DescribeDataKinds(allowedKinds), upstream.Name, DescribeDataKind(upstreamKind))));
                            }
                        }
                    }

                    // 必需输入类型检查（组合输入工具：1 点 + 1 曲线等；缺失类型一次性报告）
                    if (requiredKinds is not null)
                    {
                        HashSet<DataKind> upstreamKinds = [];
                        foreach (string inputId in inputs)
                        {
                            if (!activeById.TryGetValue(inputId, out GraphNode? upstream))
                            {
                                continue; // 引用错误已在上文报告
                            }

                            upstreamKinds.Add(NodeTypeInference.InferOutputKind(
                                upstream, toolResolver, name => FindNodeByName(graph, name)));
                        }

                        // 缺失类型若恰好由「入边里已断流的禁用上游」提供，属禁用引起的缺输入，
                        // 不阻塞整图（否则禁用一条链的源头会连带其他独立链路也不执行）
                        HashSet<DataKind> disabledInputKinds = [];
                        foreach (string inputId in node.InputIds)
                        {
                            if (nodesById.TryGetValue(inputId, out GraphNode? disabledUpstream) && !disabledUpstream.Enabled)
                            {
                                disabledInputKinds.Add(NodeTypeInference.InferOutputKind(
                                    disabledUpstream, toolResolver, name => FindNodeByName(graph, name)));
                            }
                        }

                        List<DataKind> missingKinds = [.. requiredKinds
                            .Where(kind => !upstreamKinds.Contains(kind))
                            .Where(kind => !disabledInputKinds.Contains(kind))];
                        if (missingKinds.Count > 0)
                        {
                            errors.Add(new(node.Id, string.Format(LanguageManager.Instance["EXC_MissingRequiredUpstream"], displayName, DescribeDataKinds(missingKinds))));
                        }
                    }
                }
            }

            return errors;
        }

        /// <summary>
        /// 收集「启用节点的入边指向已禁用上游」的非阻塞提示（编辑器状态栏黄字）。
        /// 这类连线在有效图上等于断开：下游本轮拿不到这一路输入，但不算配置错误
        /// （把禁用当错误会导致「禁用任一节点即整图不可执行」，与启用开关的设计意图直接冲突）。
        /// 入边全部断开的节点已连同下游从有效图整体剔除，此处额外给一条「本轮不会执行」的提示。
        /// </summary>
        /// <param name="graph">图定义</param>
        /// <returns>提示文案列表（不参与整图合法性判定）</returns>
        public static IReadOnlyList<string> CollectDisabledNotices(ProcessingGraphDefinition? graph)
        {
            List<string> notices = [];

            if (graph is null || graph.Nodes.Count == 0)
            {
                return notices;
            }

            Dictionary<string, GraphNode> nodesById = new(StringComparer.Ordinal);
            foreach (GraphNode node in graph.Nodes)
            {
                nodesById[node.Id] = node; // 重复 Id 属错误，已由 Validate 报告，此处取后者不影响提示
            }

            // 实际参与执行的节点（与引擎/校验器同一口径）：不在其中的启用节点即「入边全部失效而退出」，
            // 它不会产出任何东西，必须在状态栏说清楚，否则现场只会看到「上游一禁用、下游静默无结果」
            (List<GraphNode> activeNodes, _) = GraphEffectiveView.Resolve(graph);
            HashSet<string> activeIds = new(activeNodes.Select(n => n.Id), StringComparer.Ordinal);

            foreach (GraphNode node in graph.Nodes)
            {
                if (!node.Enabled)
                {
                    continue; // 禁用节点本身不执行，其入边无需再提示
                }

                if (!activeIds.Contains(node.Id))
                {
                    // 只为「直接断流点」（入边里存在真正被禁用的节点）提示，更下游的连带退出不重复刷屏；
                    // 禁用的校正/滤波节点属直通（数据照流），不算断流原因
                    if (node.InputIds.Any(id => nodesById.TryGetValue(id, out GraphNode? disabled)
                        && !disabled.Enabled && !GraphEffectiveView.IsPassThrough(disabled)))
                    {
                        notices.Add(string.Format(LanguageManager.Instance["VAL_AllUpstreamDisabledNotice"], node.Name));
                    }

                    continue;
                }

                foreach (string inputId in node.InputIds)
                {
                    if (nodesById.TryGetValue(inputId, out GraphNode? upstream) && !upstream.Enabled
                        && !GraphEffectiveView.IsPassThrough(upstream))
                    {
                        notices.Add(string.Format(LanguageManager.Instance["VAL_UpstreamDisabledNotice"], node.Name, upstream.Name));
                    }
                }
            }

            return notices;
        }

        /// <summary>
        /// 分区连线规则（编辑器连线时实时校验，与 <see cref="Validate"/> 使用同一规则）：
        /// 数据源无输入；输入适配器上游为数据源/输入适配器；算法上游为数据源/输入适配器/算法；
        /// 后处理输出上游为数据源/输入适配器/算法/校正/后处理输出，下游可接测试项输出/数据持久化；
        /// 输出上游仅算法；数据持久化上游为数据源/输入适配器/算法/后处理输出/输出（终点无出边）。
        /// 连线数据类型的进一步限制由各工具的 <see cref="IDataProcessingTool.InputConstraint"/> 把关
        /// （如曲线输出产出曲线，仍不能直接接入只收值/点/文本的测试项输出节点）。
        /// </summary>
        /// <param name="fromKind">连线起点（上游）节点类型</param>
        /// <param name="toKind">连线终点（下游）节点类型</param>
        /// <returns>是否允许该连线</returns>
        public static bool IsConnectionAllowed(NodeKind fromKind, NodeKind toKind)
        {
            return (fromKind, toKind) switch
            {
                // 数据源 → 输入适配器
                (NodeKind.Source, NodeKind.InputAdapter) => true,
                // 输入适配器串并联
                (NodeKind.InputAdapter, NodeKind.InputAdapter) => true,
                // 数据源/输入适配器 → 算法
                (NodeKind.Source, NodeKind.Algorithm) => true,
                (NodeKind.InputAdapter, NodeKind.Algorithm) => true,
                // 算法串并联
                (NodeKind.Algorithm, NodeKind.Algorithm) => true,
                // 数据源/输入适配器/算法/校正 → 校正（校正接入链中任意合法数据源）
                (NodeKind.Source, NodeKind.Correction) => true,
                (NodeKind.InputAdapter, NodeKind.Correction) => true,
                (NodeKind.Algorithm, NodeKind.Correction) => true,
                (NodeKind.Correction, NodeKind.Correction) => true,
                // 校正 → 算法/输出/数据持久化
                (NodeKind.Correction, NodeKind.Algorithm) => true,
                (NodeKind.Correction, NodeKind.Output) => true,
                (NodeKind.Correction, NodeKind.Persistence) => true,
                // 算法 → 输出；数据源 → 输出仅当源为标量值（类型约束在 ValidateDetailed 拦截曲线源直连输出）
                (NodeKind.Algorithm, NodeKind.Output) => true,
                (NodeKind.Source, NodeKind.Output) => true,
                // 数据源/输入适配器/算法/校正/后处理输出 → 后处理输出（界面显示类处理，可串链）
                (NodeKind.Source, NodeKind.PostOutput) => true,
                (NodeKind.InputAdapter, NodeKind.PostOutput) => true,
                (NodeKind.Algorithm, NodeKind.PostOutput) => true,
                (NodeKind.Correction, NodeKind.PostOutput) => true,
                (NodeKind.PostOutput, NodeKind.PostOutput) => true,
                // 后处理输出 → 测试项输出/数据持久化（处理后的载荷继续下流）
                (NodeKind.PostOutput, NodeKind.Output) => true,
                (NodeKind.PostOutput, NodeKind.Persistence) => true,
                // 数据源/输入适配器/算法/输出 → 数据持久化（选择性保存；持久化为终点无出边）
                (NodeKind.Source, NodeKind.Persistence) => true,
                (NodeKind.InputAdapter, NodeKind.Persistence) => true,
                (NodeKind.Algorithm, NodeKind.Persistence) => true,
                (NodeKind.Output, NodeKind.Persistence) => true,
                _ => false
            };
        }

        /// <summary>
        /// 按节点名查找图节点（类型推断的节点解析器）。
        /// 名称只在「同类型」内唯一，跨类型同名是合法的（老档案导入后计算项与输出项常常同名），
        /// 所以这里优先取能提供数据的节点：输出项是链路终点、不当任何工具的输入，
        /// 同名时取到计算项才是对的（否则类型推断会拿测试项去推上游类型）。
        /// </summary>
        private static GraphNode? FindNodeByName(ProcessingGraphDefinition graph, string name)
        {
            GraphNode? onlyOutput = null;
            foreach (GraphNode node in graph.Nodes)
            {
                if (!string.Equals(node.Name, name, StringComparison.Ordinal))
                {
                    continue;
                }

                if (node.Kind != NodeKind.Output)
                {
                    return node;
                }

                onlyOutput ??= node;
            }

            return onlyOutput;
        }

        private static string DescribeKind(NodeKind kind)
        {
            return kind switch
            {
                NodeKind.Source => LanguageManager.Instance["DESC_SourceNode"],
                NodeKind.InputAdapter => LanguageManager.Instance["DESC_InputAdapterNode"],
                NodeKind.Algorithm => "算法节点",
                NodeKind.Correction => "数据校正节点",
                NodeKind.Output => "输出节点",
                NodeKind.PostOutput => "后处理输出节点",
                NodeKind.Persistence => "数据持久化节点",
                _ => kind.ToString()
            };
        }

        /// <summary>数据类型的用户可读描述（校验错误消息用）</summary>
        public static string DescribeDataKind(DataKind kind)
        {
            return kind switch
            {
                DataKind.Value => "值",
                DataKind.Curve => "曲线",
                DataKind.Points => "点",
                DataKind.String => "字符串",
                DataKind.Dynamic => "动态",
                DataKind.TestItem => "测试项结果",
                _ => "未配置"
            };
        }

        /// <summary>数据类型集合的连接描述（如 "值、点、字符串"）</summary>
        private static string DescribeDataKinds(IReadOnlyCollection<DataKind> kinds)
        {
            return string.Join("、", kinds.Select(DescribeDataKind));
        }

        /// <summary>
        /// DFS 三色标记检测环（灰色=访问中回边即环）
        /// </summary>
        private static bool HasCycle(List<GraphNode> nodes, Dictionary<string, GraphNode> nodesById)
        {
            const int visiting = 1;
            const int done = 2;
            Dictionary<string, int> state = new(StringComparer.Ordinal);

            foreach (GraphNode node in nodes)
            {
                if (state.TryGetValue(node.Id, out int s) && s != 0)
                {
                    continue;
                }

                if (Visit(node, nodesById, state, visiting, done))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool Visit(
            GraphNode node,
            Dictionary<string, GraphNode> nodesById,
            Dictionary<string, int> state,
            int visiting,
            int done)
        {
            state[node.Id] = visiting;

            foreach (string inputId in node.InputIds)
            {
                if (!nodesById.TryGetValue(inputId, out GraphNode? upstream))
                {
                    continue; // 引用错误已在上文报告
                }

                if (state.TryGetValue(inputId, out int s) && s == visiting)
                {
                    return true; // 回到访问中的节点 = 环
                }

                if ((!state.TryGetValue(inputId, out s) || s == 0) && Visit(upstream, nodesById, state, visiting, done))
                {
                    return true;
                }
            }

            state[node.Id] = done;
            return false;
        }
    }
}
