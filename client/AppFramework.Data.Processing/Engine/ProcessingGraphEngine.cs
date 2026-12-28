using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Engine
{
    /// <summary>
    /// 数据链图执行引擎。
    /// 按拓扑序（Kahn，同级按分区层次 + 节点原始序号稳定排序）串行执行 DAG：
    /// 数据源节点产出输入曲线 → 输入适配器/算法节点执行工具（单节点异常隔离）→
    /// 输出节点执行判定管线（点/值/字符串三分支：逐轴补偿 → JudgeAxis/JudgeRange 范围判定 →
    /// Levels 分级（XAndY 按 LevelAxis 选基准轴）→ 输出轴筛选）产出测试项结果。
    /// 引擎实例线程安全（全部状态在每次 Execute 内部构造，多工位可并行复用）。
    /// </summary>
    public sealed class ProcessingGraphEngine
    {
        private readonly IDataProcessingToolRegistry _registry;

        public ProcessingGraphEngine(IDataProcessingToolRegistry registry)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        }

        /// <summary>
        /// 执行数据链图
        /// </summary>
        /// <param name="graph">图定义</param>
        /// <param name="inputCurves">输入曲线集合（键约定 "Go"/"Back"/"Total"，数据源节点按 InputKey 绑定）</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>图执行结果（测试项结果 + 全节点结果）</returns>
        public GraphExecutionResult Execute(
            ProcessingGraphDefinition graph,
            IReadOnlyDictionary<string, CurveData> inputCurves,
            CancellationToken cancellationToken = default)
            => Execute(graph, GraphInputSet.FromCurves(inputCurves), cancellationToken);

        /// <summary>
        /// 执行数据链图（曲线 + 标量稳态值统一输入集合；Source 按 InputKey 产出 Curve 或 Value）。
        /// </summary>
        public GraphExecutionResult Execute(
            ProcessingGraphDefinition graph,
            GraphInputSet inputSet,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(graph);
            ArgumentNullException.ThrowIfNull(inputSet);
            IReadOnlyDictionary<string, CurveData> inputCurves = inputSet.Curves;
            IReadOnlyDictionary<string, double> inputValues = inputSet.Values;

            // 输入全部为空时直接返回空曲线标记（采集未产出数据的跳过语义）
            if (inputSet.IsEmpty)
            {
                return GraphExecutionResult.Empty();
            }

            // 执行前强制校验（含类型输入约束；防手工编辑 JSON 绕过分区规则；编辑器已实时校验，此处兜底）
            IReadOnlyList<string> validationErrors = GraphValidator.Validate(graph, id => _registry.Get(id!));
            if (validationErrors.Count > 0)
            {
                // 图非法：每个启用的输出节点产出失败测试项，界面可直接看到配置错误
                List<TestItemResult> failedItems = graph.Nodes
                    .Where(n => n.Enabled && n.Kind == NodeKind.Output)
                    .OrderBy(n => n.SortNumber)
                    .Select(n => new TestItemResult
                    {
                        ItemName = n.Name,
                        IsSuccess = false,
                        Error = string.Format(LanguageManager.Instance["LOG_GraphIllegal"], validationErrors[0]),
                        IsOk = false,
                        SortNumber = n.SortNumber,
                        NodeId = n.Id,
                        IsHidden = n.IsHidden
                    })
                    .ToList();

                return new GraphExecutionResult
                {
                    ItemResults = failedItems,
                    OverallOk = false
                };
            }

            // 有效图：仅启用节点参与执行（禁用的校正节点例外，它直通），指向禁用/悬空节点的连线视为断开；
            // 入边全部断开的节点连同其下游一并退出执行（禁用一条链的源头不会拖垮其他独立链路）。
            // 口径与校验器共用（见 GraphEffectiveView），避免「校验按全图报错、执行按有效图跑」的矛盾
            (List<GraphNode> activeNodes, Dictionary<string, List<string>> effectiveInputs) =
                GraphEffectiveView.Resolve(graph);

            // 节点原始序号（拓扑同级稳定排序依据）
            Dictionary<string, int> originalIndex = graph.Nodes
                .Select((n, i) => (n.Id, i))
                .ToDictionary(t => t.Id, t => t.i, StringComparer.Ordinal);

            List<GraphNode> ordered = TopologicalSort(activeNodes, effectiveInputs, originalIndex);

            // 节点 Id → 节点（输出项标注溯源用：看产出标注点的上游算法节点是什么测试类型）
            Dictionary<string, GraphNode> nodeById = activeNodes.ToDictionary(n => n.Id, StringComparer.Ordinal);

            // 逐节点执行：输出表 + 节点名表（InputIds 引用键 → 名称/输出）
            Dictionary<string, NodeOutput> outputs = new(StringComparer.Ordinal);
            Dictionary<string, string> nodeNames = graph.Nodes.ToDictionary(
                n => n.Id, n => n.Name, StringComparer.Ordinal);

            List<NodeExecutionResult> nodeResults = [];
            List<TestItemResult> itemResults = [];
            List<PersistenceRequest> persistenceRequests = [];
            List<CurveDisplayRequest> curveDisplayRequests = [];
            // 参与总结果判定的输出项（执行时按节点开关分拣，循环结束后统一求总结果）
            List<TestItemResult> participatingItems = [];

            foreach (GraphNode node in ordered)
            {
                cancellationToken.ThrowIfCancellationRequested();

                List<NodeOutput> inputs = effectiveInputs[node.Id]
                    .Select(id => outputs.GetValueOrDefault(id) ?? NodeOutput.Empty)
                    .ToList();
                List<string> inputNames = effectiveInputs[node.Id]
                    .Select(id => nodeNames.GetValueOrDefault(id, id))
                    .ToList();

                // 校正/滤波工具禁用 = 不校正/不滤波：不执行工具，把上游载荷原样交给下游（详见 GraphEffectiveView.IsPassThrough）。
                // 这类节点单上游（InputConstraint.MaxUpstreamCount = 1），直接转发第一个有效上游即可。
                if (GraphEffectiveView.IsPassThrough(node))
                {
                    NodeOutput forwarded = inputs.Count > 0 ? inputs[0] : NodeOutput.Empty;
                    outputs[node.Id] = forwarded;
                    nodeResults.Add(CreateNodeResult(node, isSuccess: true, error: null, forwarded));
                    continue;
                }

                switch (node.Kind)
                {
                    case NodeKind.Source:
                        {
                            // 数据源：按 InputKey 先取曲线，再取标量稳态值（SourceKind 决定编辑/校验类型）
                            string key = node.InputKey ?? string.Empty;
                            if (inputCurves.TryGetValue(key, out CurveData? curve) && curve is not null && !curve.IsEmpty)
                            {
                                NodeOutput curveOutput = new() { Curve = curve };
                                outputs[node.Id] = curveOutput;
                                nodeResults.Add(CreateNodeResult(node, isSuccess: true, error: null, curveOutput));
                            }
                            else if (inputValues.TryGetValue(key, out double scalar))
                            {
                                NodeOutput valueOutput = new() { Value = scalar };
                                outputs[node.Id] = valueOutput;
                                nodeResults.Add(CreateNodeResult(node, isSuccess: true, error: null, valueOutput));
                            }
                            else
                            {
                                outputs[node.Id] = NodeOutput.Empty;
                                nodeResults.Add(CreateNodeResult(node, isSuccess: false,
                                    error: string.Format(LanguageManager.Instance["EXC_CurveNotExist"], key), output: null));
                            }

                            break;
                        }

                    case NodeKind.Output:
                        {
                            // 输出节点：判定管线 → 测试项结果
                            TestItemResult item = ExecuteOutputNode(
                                node, inputs, inputNames, nodeById, effectiveInputs, cancellationToken);
                            itemResults.Add(item);
                            if (node.ParticipateInOverallJudge)
                            {
                                participatingItems.Add(item);
                            }

                            // 输出载荷：判定值 + 完整测试项结果（持久化节点可收集后者）
                            NodeOutput output = new() { Value = item.Value, TestItem = item };
                            outputs[node.Id] = output;
                            nodeResults.Add(CreateNodeResult(node, item.IsSuccess, item.Error, output));

                            break;
                        }

                    default:
                        {
                            // 输入适配器/算法/后处理输出/数据持久化：解析工具执行
                            NodeOutput output = ExecuteToolNode(node, inputs, inputNames, nodeResults, cancellationToken);
                            outputs[node.Id] = output;

                            // 数据持久化节点：回填节点标识并汇总持久化请求（供外部保存链路消费）
                            if (node.Kind == NodeKind.Persistence && output.Persistence is not null)
                            {
                                output.Persistence.NodeId = node.Id;
                                output.Persistence.NodeName = node.Name;
                                persistenceRequests.Add(output.Persistence);
                            }

                            // 后处理输出节点：同口径回填节点标识并汇总曲线显示请求（供工位图表消费）
                            if (node.Kind == NodeKind.PostOutput && output.CurveDisplay is not null)
                            {
                                output.CurveDisplay.NodeId = node.Id;
                                output.CurveDisplay.NodeName = node.Name;
                                curveDisplayRequests.Add(output.CurveDisplay);

                                // 曲线包络判定参与总结果：启用判定且节点勾选参与时合成一条测试项结果，
                                // 使 overallOk 涵盖曲线 OK/NG（judgeMode=Off 时 JudgeEnabled=false，天然不参与，旧档案行为不变）
                                CurveDisplayRequest curveDisplay = output.CurveDisplay;
                                if (node.ParticipateInOverallJudge && curveDisplay.JudgeEnabled)
                                {
                                    TestItemResult curveItem = new()
                                    {
                                        ItemName = node.Name,
                                        NodeId = node.Id,
                                        IsSuccess = curveDisplay.Error is null,
                                        IsJudged = true,
                                        IsOk = curveDisplay.Error is null && curveDisplay.IsOk,
                                        Error = curveDisplay.Error
                                    };
                                    itemResults.Add(curveItem);
                                    participatingItems.Add(curveItem);
                                }
                            }

                            break;
                        }
                }
            }

            // 持久化标记：按图拓扑判断哪些测试项的产出节点直接连到数据持久化节点，
            // 仅这些项应写入持久化 payload（无下游 Persistence 节点的测试项只在界面显示、不保存）。
            HashSet<string> persistedSourceIds = new(StringComparer.Ordinal);
            foreach (GraphNode pNode in activeNodes)
            {
                if (pNode.Kind == NodeKind.Persistence && effectiveInputs.TryGetValue(pNode.Id, out List<string>? ups))
                {
                    foreach (string upId in ups)
                    {
                        persistedSourceIds.Add(upId);
                    }
                }
            }

            foreach (TestItemResult item in itemResults)
            {
                item.ShouldPersist = persistedSourceIds.Contains(item.NodeId);
            }

            // 总结果：只统计「启用 + 参与判定」的输出项（禁用项天然不在 itemResults 里，不会误拉结果）
            // 与 = 参与项全部计算成功且判定 OK（未判定项 IsOk=true，天然通过）
            // 或 = 参与项中任一计算成功且判定 OK；参与集合为空时不改判（保持 OK）
            bool overallOk = graph.OverallJudgeLogic == OverallJudgeLogic.And
                ? participatingItems.All(i => i.IsSuccess && i.IsOk)
                : participatingItems.Count == 0 || participatingItems.Any(i => i.IsSuccess && i.IsOk);

            // 总等级：输出管理指定的来源项（本轮已执行、未隐藏且计算成功）命中分级即总等级；
            // 来源项未指定/被禁用/被删除/本轮未产出 → 不输出总等级（工位侧回退占位）；
            // 总等级色块颜色 = 该项命中分级的文字色/背景色
            TestItemResult? overallSource = graph.OverallLevelSourceId is { Length: > 0 } sourceId
                ? itemResults.FirstOrDefault(i => string.Equals(i.NodeId, sourceId, StringComparison.Ordinal)
                    && i.IsSuccess && !i.IsHidden)
                : null;

            return new GraphExecutionResult
            {
                // 测试项按排序号升序输出（同号保持执行顺序；工位显示与结果保存以此顺序为准）
                ItemResults = [.. itemResults.OrderBy(i => i.SortNumber)],
                NodeResults = nodeResults,
                OverallOk = overallOk,
                OverallLevel = overallSource?.Level,
                OverallLevelTextColor = overallSource?.LevelTextColor,
                OverallLevelBackgroundColor = overallSource?.LevelBackgroundColor,
                IsEmptyCurve = false,
                PersistenceRequests = persistenceRequests,
                CurveDisplayRequests = curveDisplayRequests
            };
        }

        /// <summary>
        /// 拓扑排序（Kahn 变体）：每轮从就绪节点中选分区层次最小、原始序号最小的节点，
        /// 保证同一图定义的执行顺序稳定（层次值见 <see cref="LayerRank"/>，与枚举值解耦）。
        /// </summary>
        private static List<GraphNode> TopologicalSort(
            List<GraphNode> activeNodes,
            Dictionary<string, List<string>> effectiveInputs,
            Dictionary<string, int> originalIndex)
        {
            List<GraphNode> ordered = [];
            HashSet<string> completed = new(StringComparer.Ordinal);

            while (ordered.Count < activeNodes.Count)
            {
                GraphNode? next = null;
                int nextKind = int.MaxValue;
                int nextIndex = int.MaxValue;

                foreach (GraphNode node in activeNodes)
                {
                    if (completed.Contains(node.Id))
                    {
                        continue;
                    }

                    // 就绪 = 有效上游全部完成
                    if (!effectiveInputs[node.Id].All(completed.Contains))
                    {
                        continue;
                    }

                    int kind = LayerRank(node.Kind);
                    int index = originalIndex[node.Id];
                    if (kind < nextKind || (kind == nextKind && index < nextIndex))
                    {
                        next = node;
                        nextKind = kind;
                        nextIndex = index;
                    }
                }

                if (next is null)
                {
                    // 存在环（校验已拦截；此处兜底终止防死循环）
                    break;
                }

                ordered.Add(next);
                completed.Add(next.Id);
            }

            return ordered;
        }

        /// <summary>
        /// 分区执行层次（数据链从左到右的依赖顺序）：数据源 → 输入适配器 → 算法 → 数据校正
        /// → 后处理输出 → 测试项输出 → 数据持久化。
        /// 与 <see cref="NodeKind"/> 枚举值解耦：枚举值按档案序列化稳定性追加，
        /// 不保证等于执行层次（如 PostOutput 枚举值大于 Persistence，但层次须排在测试项输出之前）。
        /// </summary>
        private static int LayerRank(NodeKind kind)
        {
            return kind switch
            {
                NodeKind.Source => 0,
                NodeKind.InputAdapter => 1,
                NodeKind.Algorithm => 2,
                NodeKind.Correction => 3,
                NodeKind.PostOutput => 4,
                NodeKind.Output => 5,
                NodeKind.Persistence => 6,
                _ => int.MaxValue
            };
        }

        /// <summary>
        /// 执行输入适配器/算法节点：注册表解析工具 → 构造上下文 → 执行（单节点异常隔离）。
        /// 失败节点产出空 NodeOutput（下游引用其输出时按"无值"处理）。
        /// </summary>
        private NodeOutput ExecuteToolNode(
            GraphNode node,
            List<NodeOutput> inputs,
            List<string> inputNames,
            List<NodeExecutionResult> nodeResults,
            CancellationToken cancellationToken)
        {
            // 从注册表解析工具（空白 ToolId 直接判失败，兼容空工具节点）
            IDataProcessingTool? tool = string.IsNullOrWhiteSpace(node.ToolId)
                ? null
                : _registry.Get(node.ToolId);
            if (tool is null)
            {
                nodeResults.Add(CreateNodeResult(node, isSuccess: false, error: string.Format(LanguageManager.Instance["EXC_ToolNotFound"], node.ToolId), output: null));
                return NodeOutput.Empty;
            }

            ToolExecutionContext context = new(inputs, inputNames, node.Parameters, node.Name);

            ToolResult toolResult;
            try
            {
                toolResult = tool.Execute(context, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw; // 取消向上传播，终止整图执行
            }
            catch (Exception ex)
            {
                nodeResults.Add(CreateNodeResult(node, isSuccess: false, error: string.Format(LanguageManager.Instance["EXC_ToolException"], ex.Message), output: null));
                return NodeOutput.Empty;
            }

            if (!toolResult.IsSuccess)
            {
                nodeResults.Add(CreateNodeResult(node, isSuccess: false, error: toolResult.Error ?? LanguageManager.Instance["EXC_ToolExecFailed"], output: null));
                return NodeOutput.Empty;
            }

            NodeOutput output = new()
            {
                Value = toolResult.Value,
                Curve = toolResult.OutputCurve,
                Points = toolResult.Points,
                StringValue = toolResult.StringValue,
                Persistence = toolResult.Persistence,
                CurveDisplay = toolResult.CurveDisplay
            };
            nodeResults.Add(CreateNodeResult(node, isSuccess: true, error: null, output));
            return output;
        }

        /// <summary>
        /// 执行输出节点（测试项）判定管线：
        /// 曲线输入检查 → 字符串直通 → 取判定量（点优先，其次数值；ToolId 非空时先执行输出分区工具）→
        /// 点分支：逐轴补偿（X: <see cref="GraphNode.CompensationXK"/>/XB，Y: <see cref="GraphNode.CompensationYK"/>/YB）→
        /// <see cref="GraphNode.JudgeAxis"/> 各轴范围判定（X→JudgeRange 判补偿 X；Y→JudgeRange 判补偿 Y；
        /// XAndY→JudgeRange 判补偿 X 且 <see cref="GraphNode.JudgeRangeY"/> 判补偿 Y）→
        /// <see cref="GraphNode.Levels"/> 分级（XAndY 按 <see cref="GraphNode.LevelAxis"/> 选基准轴）→
        /// <see cref="GraphNode.OutputAxis"/> 输出轴筛选；值分支保持 value*K+B 语义；
        /// 输出与判定分离：无判定范围时 IsJudged=false（IsOk=true，界面显示"-"）。
        /// <para>
        /// 老档案导入的输出项带 <see cref="GraphNode.JudgeMode"/>（对标老程序 flag 语义）：
        /// AlgorithmOk = 算法产出即通过（拐点/极值类，等级恒空）；
        /// RangeRequired = 范围为空恒不通过（老程序 IsValueInRange 对空串返回 false）。
        /// </para>
        /// Marker = 点集首点（原始坐标，供工位界面曲线标注）。
        /// <see cref="TestItemResult.MarkerSourceToolId"/> = 产出该标注点的上游算法节点 ToolId（见
        /// <see cref="ResolveMarkerSourceToolId"/>），老结构图表据此只标拐点/局部峰谷。
        /// </summary>
        private TestItemResult ExecuteOutputNode(
            GraphNode node,
            List<NodeOutput> inputs,
            List<string> inputNames,
            IReadOnlyDictionary<string, GraphNode> nodeById,
            IReadOnlyDictionary<string, List<string>> effectiveInputs,
            CancellationToken cancellationToken)
        {
            // 曲线输入检查：输出项不支持曲线直接输出（与编辑时连线约束/校验器同一规则）
            if (inputs.Any(i => i.Curve is not null))
            {
                return CreateFailedItem(node, LanguageManager.Instance["EXC_CurveInputNotSupported"]);
            }

            // 字符串直通：字符串类型输入直接作为测试项输出（不执行输出工具，不参与补偿/范围判定）
            string? stringValue = inputs.FirstOrDefault(i => i.StringValue is not null)?.StringValue;
            if (stringValue is not null)
            {
                return new TestItemResult
                {
                    ItemName = node.Name,
                    IsSuccess = true,
                    IsOk = true,
                    IsJudged = false,
                    OutputAxis = OutputAxis.None,
                    StringValue = stringValue,
                    XLabel = node.XLabel,
                    YLabel = node.YLabel,
                    ValueLabel = node.ValueLabel,
                    SortNumber = node.SortNumber,
                    NodeId = node.Id,
                    IsHidden = node.IsHidden,
                    IsCalculatedItem = node.IsCalculatedItem
                };
            }

            IReadOnlyList<CurvePoint>? sourcePoints = null;
            double? rawValue = null;

            if (!string.IsNullOrWhiteSpace(node.ToolId))
            {
                // 扩展点：输出分区工具（ToolId 非空），其输出替代上游直取值参与判定
                IDataProcessingTool? tool = _registry.Get(node.ToolId);
                if (tool is null)
                {
                    return CreateFailedItem(node, string.Format(LanguageManager.Instance["EXC_ToolNotFound"], node.ToolId));
                }

                ToolExecutionContext context = new(inputs, inputNames, node.Parameters, node.Name);
                ToolResult toolResult;
                try
                {
                    toolResult = tool.Execute(context, cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return CreateFailedItem(node, string.Format(LanguageManager.Instance["EXC_ToolException"], ex.Message));
                }

                if (!toolResult.IsSuccess)
                {
                    return CreateFailedItem(node, toolResult.Error ?? LanguageManager.Instance["EXC_ToolExecFailed"]);
                }

                sourcePoints = toolResult.Points;
                rawValue = toolResult.Value;
            }
            else
            {
                // 内置测试项输出：点优先（找点类上游），其次数值（统计/表达式类上游）
                foreach (NodeOutput input in inputs)
                {
                    if (input.Points is { Count: > 0 })
                    {
                        sourcePoints = input.Points;
                        break;
                    }
                }

                if (sourcePoints is null)
                {
                    foreach (NodeOutput input in inputs)
                    {
                        if (input.Value.HasValue)
                        {
                            rawValue = input.Value;
                            break;
                        }
                    }
                }
            }

            // 点分支：判定轴各自范围判定 + 输出轴筛选（判定与输出分离）
            if (sourcePoints is { Count: > 0 })
            {
                CurvePoint first = sourcePoints[0];

                double pointX = first.X;
                double pointY = first.Y;

                // 判定范围存在性（空 = 该轴不判定；全部为空 = 未判定项，IsJudged=false）
                bool hasRangeX = !string.IsNullOrWhiteSpace(node.JudgeRange);
                bool hasRangeY = !string.IsNullOrWhiteSpace(node.JudgeRangeY);
                bool hasRange = node.JudgeAxis == JudgeAxis.XAndY
                    ? hasRangeX || hasRangeY
                    : hasRangeX;

                // 判定口径：Range→范围存在才算已判定；AlgorithmOk/RangeRequired→恒已判定（老程序总有 flag）
                bool isJudged = node.JudgeMode != OutputJudgeMode.Range || hasRange;

                // 范围判定：X/Y 单轴时 JudgeRange 判对应轴补偿值；
                // XAndY 时 JudgeRange 判补偿 X 且 JudgeRangeY 判补偿 Y（各自范围均须满足）
                bool isOk;
                if (node.JudgeMode == OutputJudgeMode.AlgorithmOk)
                {
                    // 老程序拐点/极值类：算出来就算通过，区间只是搜索范围
                    isOk = true;
                }
                else if (node.JudgeMode == OutputJudgeMode.RangeRequired && !hasRange)
                {
                    // 老程序 IsValueInRange 对空范围返回 false：角度/荷重范围缺失即 NG
                    isOk = false;
                }
                else
                {
                    isOk = node.JudgeAxis switch
                    {
                        JudgeAxis.X => !hasRangeX || RangeCollection.Parse(node.JudgeRange!).IsInRange(pointX),
                        JudgeAxis.Y => !hasRangeX || RangeCollection.Parse(node.JudgeRange!).IsInRange(pointY),
                        _ => (!hasRangeX || RangeCollection.Parse(node.JudgeRange!).IsInRange(pointX))
                            && (!hasRangeY || RangeCollection.Parse(node.JudgeRangeY!).IsInRange(pointY))
                    };
                }

                // 分级基准值：单轴取该轴补偿值；XAndY 按 LevelAxis 选择的轴
                double levelValue = node.JudgeAxis == JudgeAxis.XAndY
                    ? (node.LevelAxis == LevelAxis.Y ? pointY : pointX)
                    : (node.JudgeAxis == JudgeAxis.X ? pointX : pointY);
                // 拐点/极值类老程序 level 恒空（不参与分级）
                LevelRule? levelRule = node.JudgeMode == OutputJudgeMode.AlgorithmOk
                    ? null
                    : ResolveLevel(node.Levels, levelValue);

                // 输出轴筛选：X→仅 XValue；Y→仅 YValue；XAndY→两者（未包含的轴为 null）
                return new TestItemResult
                {
                    ItemName = node.Name,
                    IsSuccess = true,
                    Value = levelValue,
                    IsOk = isOk,
                    IsJudged = isJudged,
                    Level = levelRule?.LevelName,
                    LevelTextColor = levelRule?.Color,
                    LevelBackgroundColor = levelRule?.BackgroundColor,
                    Marker = first,
                    MarkerVisible = node.MarkerVisible,
                    MarkerShowLabel = node.MarkerShowLabel,
                    MarkerColor = node.MarkerColor,
                    MarkerLabelColor = node.MarkerLabelColor,
                    MarkerSourceToolId = ResolveMarkerSourceToolId(node, nodeById, effectiveInputs),
                    OutputAxis = node.OutputAxis,
                    XValue = node.OutputAxis is OutputAxis.X or OutputAxis.XAndY ? pointX : null,
                    YValue = node.OutputAxis is OutputAxis.Y or OutputAxis.XAndY ? pointY : null,
                    XLabel = node.XLabel,
                    YLabel = node.YLabel,
                    ValueLabel = node.ValueLabel,
                    SortNumber = node.SortNumber,
                    NodeId = node.Id,
                    IsHidden = node.IsHidden,
                    IsCalculatedItem = node.IsCalculatedItem
                };
            }

            // 值分支：判定/分级/输出直接使用上游数值，补 IsJudged（判定范围存在即已判定）
            if (rawValue.HasValue)
            {
                double outputValue = rawValue.Value;
                bool hasRange = !string.IsNullOrWhiteSpace(node.JudgeRange);
                bool isJudged = node.JudgeMode != OutputJudgeMode.Range || hasRange;

                bool isOk;
                if (node.JudgeMode == OutputJudgeMode.AlgorithmOk)
                {
                    isOk = true;
                }
                else if (!hasRange)
                {
                    // Range：未判定即通过；RangeRequired：老程序空范围恒不通过
                    isOk = node.JudgeMode != OutputJudgeMode.RangeRequired;
                }
                else
                {
                    isOk = RangeCollection.Parse(node.JudgeRange!).IsInRange(outputValue);
                }

                // 拐点/极值类老程序 level 恒空（不参与分级）
                LevelRule? levelRule = node.JudgeMode == OutputJudgeMode.AlgorithmOk
                    ? null
                    : ResolveLevel(node.Levels, outputValue);

                return new TestItemResult
                {
                    ItemName = node.Name,
                    IsSuccess = true,
                    Value = outputValue,
                    IsOk = isOk,
                    IsJudged = isJudged,
                    Level = levelRule?.LevelName,
                    LevelTextColor = levelRule?.Color,
                    LevelBackgroundColor = levelRule?.BackgroundColor,
                    OutputAxis = OutputAxis.None,
                    ValueLabel = node.ValueLabel,
                    SortNumber = node.SortNumber,
                    NodeId = node.Id,
                    IsHidden = node.IsHidden,
                    IsCalculatedItem = node.IsCalculatedItem
                };
            }

            return CreateFailedItem(node, "上游未产出可判定的数值或点（可能上游计算失败）");
        }

        /// <summary>
        /// 标注溯源回溯深度上限（正常数据链远小于此值；仅用于防止异常图成环/超深时死循环）
        /// </summary>
        private const int MaxMarkerSourceDepth = 32;

        /// <summary>
        /// 解析「产出标注点的上游算法节点 ToolId」。
        /// <para>
        /// 老程序只在拐点/局部峰谷类测试项上打标点，而输出节点自身不声明这项信息——
        /// 测试类型写在上游算法节点（如 <c>Curve.InflectionPoint</c> / <c>Curve.LocalExtrema</c>）上。
        /// 因此沿 <paramref name="effectiveInputs"/> 向上找<b>第一个</b>算法节点，取其 ToolId。
        /// </para>
        /// <para>
        /// 输出节点自身带 ToolId（输出分区工具）时直接用自身——它产出的点就是它自己的口径。
        /// 数据源/输入适配器/校正等非算法节点不声明测试类型，跳过继续往上；找不到为 null（= 不标点）。
        /// </para>
        /// </summary>
        /// <param name="outputNode">输出节点</param>
        /// <param name="nodeById">本次有效图的节点表</param>
        /// <param name="effectiveInputs">本次有效图的有效入边表</param>
        /// <returns>上游算法节点 ToolId；无则为 null</returns>
        private static string? ResolveMarkerSourceToolId(
            GraphNode outputNode,
            IReadOnlyDictionary<string, GraphNode> nodeById,
            IReadOnlyDictionary<string, List<string>> effectiveInputs)
        {
            if (!string.IsNullOrWhiteSpace(outputNode.ToolId))
            {
                return outputNode.ToolId;
            }

            HashSet<string> visited = new(StringComparer.Ordinal);
            Stack<(string Id, int Depth)> pending = new();
            PushUpstream(pending, outputNode.Id, depth: 0, effectiveInputs);

            while (pending.Count > 0)
            {
                (string id, int depth) = pending.Pop();
                if (depth > MaxMarkerSourceDepth || !visited.Add(id))
                {
                    continue;
                }

                if (!nodeById.TryGetValue(id, out GraphNode? upstream))
                {
                    continue;
                }

                if (upstream.Kind == NodeKind.Algorithm)
                {
                    return upstream.ToolId;
                }

                // 非算法节点（数据源/输入适配器/校正/透传）不声明测试类型，继续往上游找
                PushUpstream(pending, id, depth + 1, effectiveInputs);
            }

            return null;
        }

        private static void PushUpstream(
            Stack<(string Id, int Depth)> pending,
            string nodeId,
            int depth,
            IReadOnlyDictionary<string, List<string>> effectiveInputs)
        {
            if (!effectiveInputs.TryGetValue(nodeId, out List<string>? ids))
            {
                return;
            }

            for (int i = ids.Count - 1; i >= 0; i--)
            {
                pending.Push((ids[i], depth));
            }
        }

        /// <summary>
        /// 分级匹配（按 SortNumber 升序逐级匹配，命中即定级；无规则或未命中为 null）。
        /// 返回命中的规则整体，供上层取等级名与显示色/背景色。
        /// </summary>
        private static LevelRule? ResolveLevel(List<LevelRule> levels, double value)
        {
            if (levels.Count == 0)
            {
                return null;
            }

            foreach (LevelRule rule in levels.OrderBy(l => l.SortNumber))
            {
                if (RangeCollection.Parse(rule.JudgeRange).IsInRange(value))
                {
                    return rule;
                }
            }

            return null;
        }

        private static TestItemResult CreateFailedItem(GraphNode node, string error)
        {
            return new TestItemResult
            {
                ItemName = node.Name,
                IsSuccess = false,
                Error = error,
                IsOk = false,
                XLabel = node.XLabel,
                YLabel = node.YLabel,
                ValueLabel = node.ValueLabel,
                SortNumber = node.SortNumber,
                NodeId = node.Id,
                IsHidden = node.IsHidden,
                IsCalculatedItem = node.IsCalculatedItem
            };
        }

        private static NodeExecutionResult CreateNodeResult(GraphNode node, bool isSuccess, string? error, NodeOutput? output)
        {
            return new NodeExecutionResult
            {
                NodeId = node.Id,
                Name = node.Name,
                Kind = node.Kind,
                ToolId = node.ToolId,
                IsSuccess = isSuccess,
                Error = error,
                Output = output
            };
        }
    }
}
