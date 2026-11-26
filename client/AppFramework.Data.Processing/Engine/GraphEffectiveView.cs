using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Engine
{
    /// <summary>
    /// 有效图求解器：禁用的节点不参与执行；指向禁用/悬空上游的连线视为断开；
    /// 入边全部断开的节点随之退出执行（递归传播到它的下游）。
    /// 引擎（决定算什么）与校验器（决定报什么错）必须共用这一份口径，防止两处逻辑漂移——
    /// 否则会出现「校验按全图判非法、执行按有效图跑」的矛盾观感，也是「启用属性看不出如何作用」的根源。
    /// </summary>
    public static class GraphEffectiveView
    {
        /// <summary>滤波工具的 ToolId 前缀（输入适配器分区里的滑动平均 / 一阶低通 / 巴特沃斯三个滤波工具）</summary>
        public const string FilterToolIdPrefix = "Filter.";

        /// <summary>
        /// 滤波节点判定：输入适配器分区里以 <c>Filter.</c> 起头的工具。合并类适配器（<c>Curve.Merge</c>）
        /// 多上游合一，不具备「原样转发」的语义，故按 ToolId 前缀而不是整个分区识别。
        /// </summary>
        /// <param name="node">图节点</param>
        /// <returns>是否是滤波输入适配器节点</returns>
        public static bool IsFilterNode(GraphNode node)
        {
            return node.Kind == NodeKind.InputAdapter
                && node.ToolId is { Length: > 0 } toolId
                && toolId.StartsWith(FilterToolIdPrefix, StringComparison.Ordinal);
        }

        /// <summary>
        /// 直通判定：校正与滤波工具都只对数据「加工一下」，禁用即「这轮不加工」——数据原样交给下游。
        /// 这类节点不能从有效图剔除：一旦剔除，它的下游会因「入边全断」连带退出，
        /// 表现为「关掉一个校正/滤波开关，整条链就没结果了」，而现场预期只是「这轮不校正/不滤波」。
        /// 引擎遇到它不执行工具、直接转发上游载荷；校验器不校验它自身配置。
        /// <para>
        /// 滤波必须走这条口径还有现场原因：老程序与新程序的运行轮次.csv 里可能存的是已经滤过波的曲线，
        /// 批量导出时若强行再滤一遍就是二次滤波；而「禁用即断链」会让下游整串静默退出，用户只会看到导出全失败。
        /// </para>
        /// </summary>
        /// <param name="node">图节点</param>
        /// <returns>是否是「禁用但不影响数据流」的校正 / 滤波节点</returns>
        public static bool IsPassThrough(GraphNode node)
        {
            return !node.Enabled && (node.Kind == NodeKind.Correction || IsFilterNode(node));
        }

        /// <summary>
        /// 统计「本次会真的跑的滤波节点」个数（批量导出前据此决定是否提醒二次滤波）。
        /// 只数有效图里的节点：某条链路的源头已禁用时，它下游的滤波本就不会执行，不该因此弹窗打扰用户。
        /// </summary>
        /// <param name="graph">图定义</param>
        /// <returns>启用中且仍在有效图里的滤波节点个数（不存在或已全部禁用时为 0）</returns>
        public static int CountEnabledFilters(ProcessingGraphDefinition? graph)
        {
            return CountEnabled(graph, IsFilterNode);
        }

        /// <summary>
        /// 加工节点判定：滤波输入适配器 + 校正节点。两者都只对数据「加工一下」，禁用即透传。
        /// </summary>
        /// <param name="node">图节点</param>
        /// <returns>是否是对数据做二次加工的节点</returns>
        public static bool IsProcessorNode(GraphNode node)
        {
            return IsFilterNode(node) || node.Kind == NodeKind.Correction;
        }

        /// <summary>
        /// 统计「本次会真的跑的加工节点」个数（滤波 + 校正）。
        /// <para>
        /// 为什么批量导出要看这个：老程序保存的 <c>运行轮次_N.csv</c> 是<b>平滑（ProcessCurveSmoothing）+ 变位
        /// （Process_PositionOffSet）之后</b>的点，不是原始采集点；读档再跑一遍滤波/校正就是二次加工，
        /// 测试项结果自然与老程序对不上。提示用户后可对批次快照整体禁用这些节点（禁用即透传）。
        /// </para>
        /// </summary>
        /// <param name="graph">图定义</param>
        /// <returns>启用中且仍在有效图里的加工节点个数（不存在或已全部禁用时为 0）</returns>
        public static int CountEnabledProcessors(ProcessingGraphDefinition? graph)
        {
            return CountEnabled(graph, IsProcessorNode);
        }

        private static int CountEnabled(ProcessingGraphDefinition? graph, Func<GraphNode, bool> predicate)
        {
            if (graph is null)
            {
                return 0;
            }

            (List<GraphNode> activeNodes, _) = Resolve(graph);
            return activeNodes.Count(node => node.Enabled && predicate(node));
        }

        /// <summary>
        /// 把图里所有加工节点（滤波 + 校正）置为禁用（禁用即透传，见 <see cref="IsPassThrough"/>），返回改动个数。
        /// 调用方须传入「本次批次专用的图快照」，不要作用在用户正在编辑的图上。
        /// </summary>
        /// <param name="graph">图定义（批次快照）</param>
        /// <returns>被改为禁用的节点个数</returns>
        public static int DisableProcessors(ProcessingGraphDefinition? graph)
        {
            return Disable(graph, IsProcessorNode);
        }

        /// <summary>
        /// 把图里所有滤波节点置为禁用（禁用即透传，见 <see cref="IsPassThrough"/>），返回改动个数。
        /// 调用方须传入「本次批次专用的图快照」，不要作用在用户正在编辑的图上。
        /// </summary>
        /// <param name="graph">图定义（批次快照）</param>
        /// <returns>被改为禁用的节点个数</returns>
        public static int DisableFilters(ProcessingGraphDefinition? graph)
        {
            return Disable(graph, IsFilterNode);
        }

        private static int Disable(ProcessingGraphDefinition? graph, Func<GraphNode, bool> predicate)
        {
            if (graph is null)
            {
                return 0;
            }

            int disabled = 0;
            foreach (GraphNode node in graph.Nodes)
            {
                if (node.Enabled && predicate(node))
                {
                    node.Enabled = false;
                    disabled++;
                }
            }

            return disabled;
        }

        /// <summary>
        /// 求解有效图。
        /// </summary>
        /// <param name="graph">图定义</param>
        /// <returns>
        /// ActiveNodes：实际参与执行的节点（保持图定义原始顺序，拓扑同级稳定排序依据）；
        /// EffectiveInputs：节点 Id → 其有效入边上游 Id 列表（仅保留同样参与执行的上游，保持原顺序）。
        /// </returns>
        public static (List<GraphNode> ActiveNodes, Dictionary<string, List<string>> EffectiveInputs) Resolve(
            ProcessingGraphDefinition graph)
        {
            ArgumentNullException.ThrowIfNull(graph);

            HashSet<string> allIds = new(graph.Nodes.Select(n => n.Id), StringComparer.Ordinal);

            // 参与执行的节点 = 启用节点 + 禁用的校正/滤波节点（直通，见 IsPassThrough）
            HashSet<string> activeIds = new(
                graph.Nodes.Where(n => n.Enabled || IsPassThrough(n)).Select(n => n.Id), StringComparer.Ordinal);

            // 断头传播：有输入但所有入边都已失效的节点退出执行，反复到不动点（上游退出会让下游也断头）。
            // 典型场景：禁用某条曲线的数据源后，它的「滤波 → 曲线输出 → 曲线持久化」整串节点都不该继续执行——
            // 否则「至少需要一个上游 / 缺必需类型」会把整图判成非法（连带完全独立的链路也不执行），
            // 或产出失败的测试项污染总结果，即「禁用一条链却全局生效」的串扰。
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (GraphNode node in graph.Nodes)
                {
                    // 未启用（已退出）与无输入节点（数据源）不参与断头判定；禁用的校正/滤波节点仍在
                    // activeIds 里（直通），但它自己的入边全断时也无东西可转发，照旧退出
                    if (!activeIds.Contains(node.Id) || node.InputIds.Count == 0)
                    {
                        continue;
                    }

                    bool hasActiveInput = false;
                    bool hasDanglingInput = false;
                    foreach (string inputId in node.InputIds)
                    {
                        if (activeIds.Contains(inputId))
                        {
                            hasActiveInput = true;
                        }
                        else if (!allIds.Contains(inputId))
                        {
                            hasDanglingInput = true;
                        }
                    }

                    // 悬空引用（Id 根本不存在）属数据完整性问题：保留节点，交给校验器照旧报错
                    if (hasActiveInput || hasDanglingInput)
                    {
                        continue;
                    }

                    activeIds.Remove(node.Id);
                    changed = true;
                }
            }

            List<GraphNode> activeNodes = [.. graph.Nodes.Where(n => activeIds.Contains(n.Id))];

            Dictionary<string, List<string>> effectiveInputs = new(StringComparer.Ordinal);
            foreach (GraphNode node in activeNodes)
            {
                effectiveInputs[node.Id] = [.. node.InputIds.Where(activeIds.Contains)];
            }

            return (activeNodes, effectiveInputs);
        }
    }
}
