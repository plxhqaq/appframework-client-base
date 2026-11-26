using System.Globalization;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Legacy
{
    /// <summary>
    /// 表格 → 数据链图。生成原则：
    /// ① 模块声明的每条输入曲线一条 Source（生成的档案默认覆盖全部曲线）；档案级滤波按「每个数据源一个 InputAdapter」落成节点；
    /// ② 每条测试项 = 算法 →（可选校正）→ 输出，拐点/极值不补偿、不判定、不分级（与老程序一致）；
    /// ③ 每条计算项 = Math.Expression（变量指向被引用行的算法节点）→（可选校正）→ 输出，
    ///    被引用行沿其补偿轴的 K/B 以 <c>(A*K+B)</c> 烘焙进表达式（老程序取的就是补偿后的原始值）；
    /// ④ 每条曲线在源/滤波之后分叉出「曲线输出 → 曲线持久化」，全部启用的测试项输出再接一个「数据持久化」，
    ///    保证一键生成即具备曲线显示、曲线落盘、结果落盘与工位截图的默认链路；
    ///    曲线输出节点名取曲线原始输入名（同名加序号，它同时是图表图例），颜色各取一只。
    /// 生成前先做工具/数据源体检，任何一个不可满足都返回 Error 且不产出图（不允许静默丢滤波）。
    /// </summary>
    public static class GraphTableConverter
    {
        private const double ColumnStep = 276;
        private const double RowStep = 160;
        private const double OriginX = 40;
        private const double OriginY = 60;

        /// <summary>备用曲线色板：模块未声明数据源默认色时按下标取用，保证同图多条曲线不重色（与状态灯四色无关，仅取色相分散的一组）</summary>
        private static readonly string[] FallbackCurveColors =
            ["#F5222D", "#1677FF", "#52C41A", "#FA8C16", "#722ED1", "#13C2C2"];

        /// <summary>生成数据链图。</summary>
        /// <param name="table">表格文档</param>
        /// <param name="moduleSourceKeys">模块声明的数据源键（Go/Back/Total）</param>
        /// <param name="toolRegistry">工具注册表（用于滤波/算法工具可用性校验；null 表示不校验）</param>
        public static GraphConversionResult Convert(
            GraphTableDocument table,
            IReadOnlyCollection<string> moduleSourceKeys,
            IDataProcessingToolRegistry? toolRegistry = null)
        {
            ArgumentNullException.ThrowIfNull(moduleSourceKeys);

            // 只有键的调用方（无模块描述符场景）：曲线名/颜色走回退规则
            List<LegacyCurveSource> curveSources = [.. moduleSourceKeys.Select(key => new LegacyCurveSource(key))];
            return Convert(table, curveSources, toolRegistry);
        }

        /// <summary>生成数据链图（带曲线名称与颜色：曲线输出用曲线原名作节点名、用数据源默认色作曲线色）。</summary>
        /// <param name="table">表格文档</param>
        /// <param name="curveSources">模块声明的数据源（键 + 本地化名 + 图表颜色）</param>
        /// <param name="toolRegistry">工具注册表（用于滤波/算法工具可用性校验；null 表示不校验）</param>
        public static GraphConversionResult Convert(
            GraphTableDocument table,
            IReadOnlyList<LegacyCurveSource> curveSources,
            IDataProcessingToolRegistry? toolRegistry = null)
        {
            ArgumentNullException.ThrowIfNull(table);
            ArgumentNullException.ThrowIfNull(curveSources);

            Builder builder = new(table, curveSources, toolRegistry);
            return builder.Build();
        }

        /// <summary>读取区间字符串第一段的下限（老程序 14-17 型用范围下限作为最近点目标值）。</summary>
        internal static bool TryGetFirstRangeLow(string? range, out double low)
        {
            low = 0;
            if (string.IsNullOrWhiteSpace(range))
            {
                return false;
            }

            string text = range.Trim();
            int start = text.IndexOfAny(['[', '(']);
            if (start >= 0)
            {
                int comma = text.IndexOf(',', start + 1);
                if (comma < 0)
                {
                    return false;
                }

                return double.TryParse(
                    text[(start + 1)..comma].Trim(),
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out low);
            }

            int separator = text.IndexOf(',');
            string candidate = separator >= 0 ? text[..separator] : text;
            return double.TryParse(candidate.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out low);
        }

        private sealed class Builder
        {
            private readonly GraphTableDocument _table;
            private readonly IReadOnlyCollection<string> _moduleSourceKeys;
            private readonly IDataProcessingToolRegistry? _toolRegistry;

            private readonly List<GraphNode> _nodes = [];
            private readonly List<GraphTableDiagnostic> _diagnostics = [];
            /// <summary>
            /// 节点名占用表：按节点种类分开记——不同种类之间允许同名（见 <see cref="UniqueName"/>）。
            /// </summary>
            private readonly Dictionary<NodeKind, HashSet<string>> _usedNames = [];
            private readonly Dictionary<string, GraphNode> _sources = new(StringComparer.Ordinal);
            private readonly Dictionary<string, GraphNode> _filters = new(StringComparer.Ordinal);

            /// <summary>测试项旧 Id → 该行的算法节点（计算项变量按名引用它）</summary>
            private readonly Dictionary<Guid, (GraphTableTestItemRow Row, LegacyTestTypeInfo Info, GraphNode Algorithm)> _testNodes = [];

            /// <summary>测试项旧 Id → 该行的输出节点（总等级来源用）</summary>
            private readonly Dictionary<Guid, GraphNode> _testOutputs = [];

            /// <summary>曲线键 → 本地化名（曲线输出节点命名用；缺失时退回旧命名）</summary>
            private readonly Dictionary<string, string> _curveNames = new(StringComparer.Ordinal);

            /// <summary>曲线键 → 图表颜色（取自数据源声明的默认色）</summary>
            private readonly Dictionary<string, string> _curveColors = new(StringComparer.Ordinal);

            /// <summary>已分配过的曲线颜色（同图不允许重色，大小写不敏感）</summary>
            private readonly HashSet<string> _usedCurveColors = new(StringComparer.OrdinalIgnoreCase);

            /// <summary>数据源创建顺序（曲线输出与配色按下标分配，不依赖字典遍历顺序）</summary>
            private readonly List<string> _sourceOrder = [];

            /// <summary>老程序必需判定范围但档案里为空的测试项名（按老程序口径恒判 NG，只提警告不阻断）</summary>
            private readonly List<string> _rangeWarnings = [];

            private int _nextId = 1;

            public Builder(
                GraphTableDocument table,
                IReadOnlyList<LegacyCurveSource> curveSources,
                IDataProcessingToolRegistry? toolRegistry)
            {
                _table = table;
                _moduleSourceKeys = [.. curveSources.Select(source => source.Key)];
                _toolRegistry = toolRegistry;
                foreach (LegacyCurveSource source in curveSources)
                {
                    string? displayName = source.DisplayName;
                    if (!string.IsNullOrWhiteSpace(displayName))
                    {
                        _curveNames[source.Key] = displayName.Trim();
                    }

                    string? colorHex = source.ColorHex;
                    if (!string.IsNullOrWhiteSpace(colorHex))
                    {
                        _curveColors[source.Key] = colorHex.Trim();
                    }
                }
                _diagnostics.AddRange(table.Diagnostics);
            }

            public GraphConversionResult Build()
            {
                List<(GraphTableTestItemRow Row, LegacyTestTypeInfo Info)> testRows = CollectTestRows();
                bool abort = !ValidateFilter() || !ValidateSources(testRows);

                GraphConversionStatistics statistics = new();

                if (!abort)
                {
                    CreateSourcesAndFilters(statistics);
                    foreach ((GraphTableTestItemRow row, LegacyTestTypeInfo info) in testRows)
                    {
                        BuildTestItemChain(row, info, statistics);
                    }

                    BuildCalculationChains(statistics);
                    BuildCurveDisplayChains(statistics);
                    BuildDataSink(statistics);
                    AssignLayout();
                }

                FillStatistics(statistics);
                foreach (string rowName in _rangeWarnings)
                {
                    // 空判定范围：老程序恒判 NG（IsValueInRange 对空串返回 false），节点已带上 RangeRequired 模式
                    _diagnostics.Add(GraphTableDiagnostic.Warning(GraphTableDiagnosticCode.JudgeRangeEmpty, rowName));
                }

                bool hasErrors = _diagnostics.Any(d => d.Severity == GraphTableSeverity.Error);
                if (testRows.Count == 0 && _table.Calculations.Count == 0)
                {
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.NothingToGenerate));
                    hasErrors = true;
                }

                return new GraphConversionResult
                {
                    Graph = hasErrors ? null : new ProcessingGraphDefinition
                    {
                        Nodes = _nodes,
                        OverallLevelSourceId = ResolveOverallLevelSource()
                    },
                    Diagnostics = _diagnostics,
                    Statistics = statistics
                };
            }

            /// <summary>筛出可生成的测试项行（类型未选/不识别只跳过，不阻断整表）。</summary>
            private List<(GraphTableTestItemRow Row, LegacyTestTypeInfo Info)> CollectTestRows()
            {
                List<(GraphTableTestItemRow, LegacyTestTypeInfo)> rows = [];
                foreach (GraphTableTestItemRow row in _table.TestItems)
                {
                    // 按表格自带的映射表解析：同码在扭力/虚位两张表里语义不同，
                    // 用全局表会把回程项建成去程链
                    if (!_table.Mapping.TryGet(row.TestTypeCode, out LegacyTestTypeInfo info))
                    {
                        _diagnostics.Add(GraphTableDiagnostic.Warning(
                            GraphTableDiagnosticCode.UnsupportedTestType,
                            row.TestTypeCode.ToString(CultureInfo.InvariantCulture),
                            row.Name));
                        continue;
                    }

                    rows.Add((row, info));
                }

                return rows;
            }

            /// <summary>档案级滤波体检：工具缺失或未知类型都是硬错误（不能静默丢滤波）。</summary>
            private bool ValidateFilter()
            {
                LegacyFilterSettings filter = _table.Filter;
                if (!filter.IsEnabled && !filter.IsUnsupported)
                {
                    return true;
                }

                if (filter.IsUnsupported)
                {
                    _diagnostics.Add(GraphTableDiagnostic.Error(
                        GraphTableDiagnosticCode.FilterToolMissing,
                        filter.Type.ToString(CultureInfo.InvariantCulture)));
                    return false;
                }

                if (_toolRegistry is not null && _toolRegistry.Get(filter.ToolId) is null)
                {
                    _diagnostics.Add(GraphTableDiagnostic.Error(
                        GraphTableDiagnosticCode.FilterToolMissing,
                        filter.ToolId));
                    return false;
                }

                if (filter.Type == 3)
                {
                    // 老档案没有采样率字段（老程序从硬件配置取），只能按新工具默认值导入并提示核对
                    _diagnostics.Add(GraphTableDiagnostic.Warning(
                        GraphTableDiagnosticCode.SampleRateDefaulted,
                        "1000"));
                }

                return true;
            }

            /// <summary>数据源体检：表格用到的曲线必须由模块声明，否则无法建图。</summary>
            private bool ValidateSources(List<(GraphTableTestItemRow Row, LegacyTestTypeInfo Info)> testRows)
            {
                bool ok = true;
                foreach (LegacyCurve curve in EnumerateUsedCurves(testRows))
                {
                    string key = ToInputKey(curve);
                    if (!_moduleSourceKeys.Contains(key))
                    {
                        _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.SourceNotInModule, key));
                        ok = false;
                    }
                }

                return ok;
            }

            private IEnumerable<LegacyCurve> EnumerateUsedCurves(List<(GraphTableTestItemRow Row, LegacyTestTypeInfo Info)> testRows)
            {
                // 计算项行按 CalculateTypeCode 派生的曲线（增强/查找类型）也纳入，
                // CustomFormula 的 Curve 为 None 不参与。
                if (testRows.Any(r => r.Info.Curve == LegacyCurve.Go)
                    || _table.Calculations.Any(c => c.Curve == LegacyCurve.Go))
                {
                    yield return LegacyCurve.Go;
                }

                if (testRows.Any(r => r.Info.Curve == LegacyCurve.Back)
                    || _table.Calculations.Any(c => c.Curve == LegacyCurve.Back))
                {
                    yield return LegacyCurve.Back;
                }
            }

            private void CreateSourcesAndFilters(GraphConversionStatistics statistics)
            {
                // 生成的档案默认要为模块声明的全部输入曲线建源：曲线输出/曲线持久化链需要每条曲线都有源，
                // 只建表格用到的曲线时，档案里没用到的那条曲线（如只用去程时的回程/总曲线）根本不出现在图上。
                foreach (string key in _moduleSourceKeys.Distinct(StringComparer.Ordinal))
                {
                    if (string.IsNullOrWhiteSpace(key) || _sources.ContainsKey(key))
                    {
                        continue;
                    }

                    GraphNode source = new()
                    {
                        Id = NextId(),
                        Kind = NodeKind.Source,
                        Name = UniqueName(NodeKind.Source, key),
                        InputKey = key
                    };
                    _sources[key] = source;
                    _sourceOrder.Add(key);
                    _nodes.Add(source);
                    statistics.SourceCount++;
                }

                if (!_table.Filter.IsEnabled)
                {
                    return;
                }

                foreach ((string key, GraphNode source) in _sources)
                {
                    GraphNode filter = new()
                    {
                        Id = NextId(),
                        Kind = NodeKind.InputAdapter,
                        Name = UniqueName(NodeKind.InputAdapter, $"{source.Name}·滤波"),
                        ToolId = _table.Filter.ToolId,
                        InputIds = [source.Id],
                        Parameters = BuildFilterParameters(_table.Filter)
                    };
                    _filters[key] = filter;
                    _nodes.Add(filter);
                    statistics.FilterCount++;
                }
            }

            /// <summary>
            /// 每条曲线在源/滤波之后分叉出「曲线输出 → 曲线持久化」链（不经过任何算法）：
            /// 生成的档案默认要把模块支持的全部曲线显示到图表并落盘，缺链只能现场手工补节点。
            /// 上游取滤波节点（老程序滤波后直接覆写采集曲线，判定/图/存盘用的都是同一条滤波后曲线），
            /// 无档案级滤波时直接挂数据源。
            /// 曲线输出就是图表图例，所以节点名取曲线原始输入名（去程/回程/全程，同名自动加序号）；
            /// 颜色按曲线各取一只（优先用数据源声明的默认色），不再全部用同一个默认橙。
            /// </summary>
            private void BuildCurveDisplayChains(GraphConversionStatistics statistics)
            {
                // 按下标遍历创建顺序：颜色分配需要稳定次序（字典遍历顺序不可依赖）
                for (int index = 0; index < _sourceOrder.Count; index++)
                {
                    string key = _sourceOrder[index];
                    GraphNode source = _sources[key];
                    string upstreamId = _filters.TryGetValue(key, out GraphNode? filter) ? filter.Id : source.Id;
                    string? curveName = CurveNameOf(key);

                    GraphNode display = new()
                    {
                        Id = NextId(),
                        Kind = NodeKind.PostOutput,
                        Name = UniqueName(NodeKind.PostOutput, curveName ?? $"{source.Name}·曲线输出"),
                        ToolId = "Output.CurveDisplay",
                        InputIds = [upstreamId],
                        Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["curveColor"] = ResolveCurveColor(key, index),
                            ["showOnChart"] = true
                        }
                    };
                    _nodes.Add(display);
                    statistics.CurveOutputCount++;

                    GraphNode sink = new()
                    {
                        Id = NextId(),
                        Kind = NodeKind.Persistence,
                        Name = UniqueName(NodeKind.Persistence, curveName is null ? $"{source.Name}·曲线持久化" : $"{curveName}·曲线持久化"),
                        ToolId = "Persist.CurveSink",
                        InputIds = [display.Id],
                        Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                        {
                            ["exportXlsx"] = true
                        }
                    };
                    _nodes.Add(sink);
                    statistics.PersistenceCount++;
                }
            }

            /// <summary>
            /// 曲线原始输入名（模块声明的本地化名）；未声明或与键相同时返回 null，
            /// 调用方退回旧命名「源名·曲线输出」——曲线输出与数据源节点不该同名（同名会被加序号）。
            /// </summary>
            private string? CurveNameOf(string key)
            {
                if (!_curveNames.TryGetValue(key, out string? name) || string.IsNullOrWhiteSpace(name))
                {
                    return null;
                }

                string trimmed = name.Trim();
                return string.Equals(trimmed, key, StringComparison.Ordinal) ? null : trimmed;
            }

            /// <summary>曲线颜色：优先取数据源声明的默认色，缺省或已被占用时从备用色板取第一只未使用的。</summary>
            private string ResolveCurveColor(string key, int index)
            {
                if (_curveColors.TryGetValue(key, out string? color) && !string.IsNullOrWhiteSpace(color))
                {
                    string declared = color.Trim();
                    if (_usedCurveColors.Add(declared))
                    {
                        return declared;
                    }
                }

                for (int offset = 0; offset < FallbackCurveColors.Length; offset++)
                {
                    string candidate = FallbackCurveColors[(index + offset) % FallbackCurveColors.Length];
                    if (_usedCurveColors.Add(candidate))
                    {
                        return candidate;
                    }
                }

                return FallbackCurveColors[index % FallbackCurveColors.Length];
            }

            /// <summary>
            /// 数据持久化节点：接住全部启用测试项输出（含计算项），使生成的档案默认落盘。
            /// 只接启用输出：禁用输出的边在校验/执行的有效图上等于断开，全接上反而会多出「输入指向禁用节点」提示；
            /// 一个启用输出都没有时不建节点（校验器要求持久化节点至少一个上游，否则整图不可执行）。
            /// </summary>
            private void BuildDataSink(GraphConversionStatistics statistics)
            {
                List<GraphNode> outputs = [.. _nodes.Where(n => n.Kind == NodeKind.Output && n.Enabled)];
                if (outputs.Count == 0)
                {
                    return;
                }

                GraphNode sink = new()
                {
                    Id = NextId(),
                    Kind = NodeKind.Persistence,
                    Name = UniqueName(NodeKind.Persistence, "数据持久化"),
                    ToolId = "Persist.DataSink",
                    InputIds = [.. outputs.Select(n => n.Id)],
                    Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        // 默认不开工位截图：与 ToolParameterCatalog DefaultValue=false 保持一致，
                        // 日产量 3000+ 时两张 PNG 会使每轮数据超过 2.5MB，无法撑到 180 天存储期限。
                        ["saveScreenshot"] = false
                    }
                };
                _nodes.Add(sink);
                statistics.PersistenceCount++;
            }

            private static Dictionary<string, object?> BuildFilterParameters(LegacyFilterSettings filter)
            {
                int times = Math.Max(1, filter.Times);
                Dictionary<string, object?> parameters = new(StringComparer.Ordinal)
                {
                    ["times"] = times
                };

                switch (filter.Type)
                {
                    case 1:
                        parameters["windowSize"] = Math.Max(1, filter.WindowSize);
                        break;
                    case 2:
                        parameters["alpha"] = Math.Clamp(filter.Alpha, 0d, 1d);
                        break;
                    case 3:
                        parameters["cutoffFrequency"] = filter.CutoffFrequency > 0 ? filter.CutoffFrequency : 10d;
                        // 老档案未保存采样率：按新工具默认 1000 Hz（生成前已出 Warning 提示核对）
                        parameters["sampleRate"] = 1000d;
                        break;
                }

                return parameters;
            }

            private void BuildTestItemChain(
                GraphTableTestItemRow row,
                LegacyTestTypeInfo info,
                GraphConversionStatistics statistics)
            {
                string curveKey = ToInputKey(info.Curve);
                string upstreamId = _filters.TryGetValue(curveKey, out GraphNode? filter)
                    ? filter.Id
                    : _sources[curveKey].Id;

                Dictionary<string, object?> parameters = BuildAlgorithmParameters(row, info);
                if (parameters.Count == 0)
                {
                    // 搜索区间缺失：老程序会算不出结果，这里直接报错让用户在表格里补全后重生成
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.RangeEmpty, row.Name));
                    return;
                }

                GraphNode algorithm = new()
                {
                    Id = NextId(),
                    Kind = NodeKind.Algorithm,
                    Name = UniqueName(NodeKind.Algorithm, string.IsNullOrWhiteSpace(row.Name) ? $"{row.TestTypeCode}型测试项" : row.Name),
                    ToolId = AlgorithmToolId(info),
                    InputIds = [upstreamId],
                    Parameters = parameters,
                    Enabled = row.IsEnabled
                };
                _nodes.Add(algorithm);
                statistics.AlgorithmCount++;
                _testNodes[row.SourceId] = (row, info, algorithm);

                string outputUpstreamId = algorithm.Id;
                if (info.SupportsJudge && NeedsCorrection(row))
                {
                    GraphNode correction = BuildCorrection(row, info, algorithm);
                    _nodes.Add(correction);
                    statistics.CorrectionCount++;
                    outputUpstreamId = correction.Id;
                }

                GraphNode output = new()
                {
                    Id = NextId(),
                    Kind = NodeKind.Output,
                    Name = UniqueOutputName(row.Name, $"{row.TestTypeCode}型测试项"),
                    InputIds = [outputUpstreamId],
                    Enabled = row.IsEnabled,
                    IsHidden = row.IsHidden,
                    ParticipateInOverallJudge = row.JudgeEnabled,
                    SortNumber = row.SortNumber,
                    Levels = info.SupportsJudge ? [.. row.Levels] : []
                };

                ApplyOutputJudgement(output, row, info);
                _nodes.Add(output);
                _testOutputs[row.SourceId] = output;
                statistics.OutputCount++;
            }

            private static string AlgorithmToolId(LegacyTestTypeInfo info) => info.Kind switch
            {
                LegacyTestKind.MaxY or LegacyTestKind.MinY or LegacyTestKind.AverageY
                    or LegacyTestKind.MaxX or LegacyTestKind.MinX or LegacyTestKind.AverageX
                    => "Curve.SectionStatistics",
                LegacyTestKind.XByY or LegacyTestKind.YByX => "Curve.Interpolate",
                LegacyTestKind.InflectionConcave or LegacyTestKind.InflectionConvex
                    or LegacyTestKind.DescendingInflectionConcave or LegacyTestKind.DescendingInflectionConvex
                    => "Curve.InflectionPoint",
                _ => "Curve.LocalExtrema"
            };

            /// <summary>算法参数；返回空字典表示必需的搜索区间缺失（调用方按错误处理）。</summary>
            private static Dictionary<string, object?> BuildAlgorithmParameters(GraphTableTestItemRow row, LegacyTestTypeInfo info)
            {
                Dictionary<string, object?> parameters = new(StringComparer.Ordinal);
                string angle = (row.AngleRange ?? string.Empty).Trim();
                string torque = (row.TorqueRange ?? string.Empty).Trim();

                switch (info.Kind)
                {
                    case LegacyTestKind.MaxY:
                    case LegacyTestKind.MinY:
                        if (angle.Length == 0)
                        {
                            return [];
                        }

                        parameters["axis"] = "Y";
                        parameters["statistic"] = info.Kind == LegacyTestKind.MaxY ? "Max" : "Min";
                        parameters["range"] = angle;
                        break;

                    case LegacyTestKind.AverageY:
                        if (angle.Length == 0)
                        {
                            return [];
                        }

                        parameters["axis"] = "Y";
                        parameters["statistic"] = "Average";
                        parameters["range"] = angle;
                        break;

                    case LegacyTestKind.MaxX:
                    case LegacyTestKind.MinX:
                        if (torque.Length == 0)
                        {
                            return [];
                        }

                        parameters["axis"] = "X";
                        parameters["statistic"] = info.Kind == LegacyTestKind.MaxX ? "Max" : "Min";
                        parameters["range"] = torque;
                        break;

                    case LegacyTestKind.AverageX:
                        if (torque.Length == 0)
                        {
                            return [];
                        }

                        parameters["axis"] = "X";
                        parameters["statistic"] = "Average";
                        parameters["range"] = torque;
                        break;

                    case LegacyTestKind.XByY:
                        // 旧实现：以扭矩范围下限为目标值，在整条曲线里找 Y 最近点，输出该点 X（查询轴 Y）
                        if (!TryGetFirstRangeLow(torque, out double yTarget))
                        {
                            return [];
                        }

                        parameters["queryAxis"] = "Y";
                        parameters["targetValue"] = yTarget;
                        break;

                    case LegacyTestKind.YByX:
                        if (!TryGetFirstRangeLow(angle, out double xTarget))
                        {
                            return [];
                        }

                        parameters["queryAxis"] = "X";
                        parameters["targetValue"] = xTarget;
                        break;

                    case LegacyTestKind.InflectionConcave:
                    case LegacyTestKind.InflectionConvex:
                    case LegacyTestKind.DescendingInflectionConcave:
                    case LegacyTestKind.DescendingInflectionConvex:
                        parameters["concavity"] = info.Kind is LegacyTestKind.InflectionConcave
                            or LegacyTestKind.DescendingInflectionConcave
                            ? "Concave"
                            : "Convex";
                        parameters["descending"] = info.Kind is LegacyTestKind.DescendingInflectionConcave
                            or LegacyTestKind.DescendingInflectionConvex;
                        if (angle.Length > 0)
                        {
                            parameters["range"] = angle;
                        }

                        if (torque.Length > 0)
                        {
                            parameters["yRange"] = torque;
                        }

                        break;

                    default:
                        parameters["type"] = info.Kind == LegacyTestKind.ExtremaValley ? "Valley" : "Peak";
                        if (angle.Length > 0)
                        {
                            parameters["range"] = angle;
                        }

                        if (torque.Length > 0)
                        {
                            parameters["yRange"] = torque;
                        }

                        break;
                }

                return parameters;
            }

            private static bool NeedsCorrection(GraphTableTestItemRow row)
                => !row.CompensationK.Equals(1.0d) || !row.CompensationB.Equals(0.0d);

            private GraphNode BuildCorrection(GraphTableTestItemRow row, LegacyTestTypeInfo info, GraphNode algorithm)
            {
                bool pointOutput = info.OutputsPoint;
                Dictionary<string, object?> parameters = new(StringComparer.Ordinal);
                if (pointOutput)
                {
                    if (info.CompensatesY)
                    {
                        parameters["xMode"] = "None";
                        parameters["yMode"] = "Linear";
                        parameters["yK"] = row.CompensationK;
                        parameters["yB"] = row.CompensationB;
                    }
                    else
                    {
                        parameters["xMode"] = "Linear";
                        parameters["yMode"] = "None";
                        parameters["xK"] = row.CompensationK;
                        parameters["xB"] = row.CompensationB;
                    }
                }
                else
                {
                    parameters["mode"] = "Linear";
                    parameters["k"] = row.CompensationK;
                    parameters["b"] = row.CompensationB;
                }

                return new GraphNode
                {
                    Id = NextId(),
                    Kind = NodeKind.Correction,
                    Name = UniqueName(NodeKind.Correction, $"{algorithm.Name}·校正"),
                    ToolId = pointOutput ? "Correct.Point" : "Correct.Value",
                    InputIds = [algorithm.Id],
                    Parameters = parameters,
                    Enabled = row.IsEnabled
                };
            }

            private void ApplyOutputJudgement(GraphNode output, GraphTableTestItemRow row, LegacyTestTypeInfo info)
            {
                if (!info.SupportsJudge)
                {
                    // 拐点/极值只给点，不补偿、不按范围判定、不分级：老程序 flag 恒 true、level 空。
                    // 其区间是老算法的搜索范围，不能当判定范围用。
                    output.JudgeAxis = JudgeAxis.X;
                    output.JudgeRange = null;
                    output.JudgeMode = OutputJudgeMode.AlgorithmOk;
                    return;
                }

                output.OutputAxis = OutputAxis.XAndY;
                if (info.CompensatesY)
                {
                    output.JudgeAxis = JudgeAxis.Y;
                    output.JudgeRange = string.IsNullOrWhiteSpace(row.TorqueRange) ? null : row.TorqueRange;
                }
                else
                {
                    output.JudgeAxis = JudgeAxis.X;
                    output.JudgeRange = string.IsNullOrWhiteSpace(row.AngleRange) ? null : row.AngleRange;
                }

                // 老程序空判定范围 = 恒 NG（IsValueInRange 对空串返回 false）。
                // 不能降级成「不判定」：否则老程序判 NG 的项在新程序里会变成 N/A，总结果口径跟着变。
                if (output.JudgeRange is null)
                {
                    output.JudgeMode = OutputJudgeMode.RangeRequired;
                    if (row.JudgeEnabled)
                    {
                        _rangeWarnings.Add(row.Name);
                    }
                }
            }

            private void BuildCalculationChains(GraphConversionStatistics statistics)
            {
                foreach (GraphTableCalculationRow calc in _table.Calculations)
                {
                    LegacyCalculationTypeInfo? info = calc.CalculationInfo;
                    if (info is null)
                    {
                        // 目录未登记的计算类型（手改坏/虚位工程多出）：舍弃并出诊断
                        _diagnostics.Add(GraphTableDiagnostic.Error(
                            GraphTableDiagnosticCode.UnsupportedCalculateType,
                            calc.CalculateTypeCode.ToString(CultureInfo.InvariantCulture),
                            calc.Name));
                        continue;
                    }

                    GraphNode? algorithm = info.Kind switch
                    {
                        LegacyCalculationKind.CustomFormula => BuildFormulaCalculationNode(calc, statistics),
                        LegacyCalculationKind.Interval => BuildIntervalCalculationNode(calc, info, statistics),
                        LegacyCalculationKind.Lookup => BuildLookupCalculationNode(calc, info, statistics),
                        _ => null
                    };

                    if (algorithm is null)
                    {
                        // 子构建已出诊断（表达式空/参考行不支持/区间缺失），跳过本行不阻断整表
                        continue;
                    }

                    string upstreamId = algorithm.Id;
                    if (NeedsCalculationCorrection(calc))
                    {
                        GraphNode correction = BuildCalculationCorrection(calc, algorithm);
                        _nodes.Add(correction);
                        statistics.CorrectionCount++;
                        upstreamId = correction.Id;
                    }

                    // 判定轴：CustomFormula 恒 Y（旧口径）；增强/查找按结果轴（统计轴 / 查询轴的另一轴）——结果在 X 判 X，在 Y 判 Y
                    string? derivedAxis = info.OutputAxis;
                    _nodes.Add(new GraphNode
                    {
                        Id = NextId(),
                        Kind = NodeKind.Output,
                        Name = UniqueOutputName(calc.Name, "计算项"),
                        InputIds = [upstreamId],
                        Enabled = calc.IsEnabled,
                        IsHidden = calc.IsHidden,
                        ParticipateInOverallJudge = calc.JudgeEnabled,
                        SortNumber = calc.SortNumber,
                        JudgeAxis = derivedAxis == "X" ? JudgeAxis.X : JudgeAxis.Y,
                        JudgeRange = string.IsNullOrWhiteSpace(calc.JudgeRange) ? null : calc.JudgeRange,
                        Levels = [.. calc.Levels],
                        // 老程序 CalculateTestParams：老结构汇总 CSV 的数值列名要带「计算值」后缀
                        IsCalculatedItem = true
                    });
                    statistics.OutputCount++;
                }
            }

            /// <summary>CustomFormula（0）：现有 Math.Expression 路径（变量按首现顺序命名、K/B 烘焙）逐字保留。</summary>
            private GraphNode? BuildFormulaCalculationNode(GraphTableCalculationRow calc, GraphConversionStatistics statistics)
            {
                if (!TryBuildExpression(calc, out string expression, out Dictionary<string, string> variables,
                        out Dictionary<string, string> axes, out List<GraphNode> referencedAlgorithms,
                        out bool referenceFailed))
                {
                    // 引用不存在的行：TryBuildExpression 内已出 CalculationReferenceUnsupported；
                    // 其余情况（表达式空、无变量）在此补 ExpressionEmpty
                    if (!referenceFailed)
                    {
                        _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.ExpressionEmpty, calc.Name));
                    }

                    return null;
                }

                GraphNode math = new()
                {
                    Id = NextId(),
                    Kind = NodeKind.Algorithm,
                    Name = UniqueName(NodeKind.Algorithm, string.IsNullOrWhiteSpace(calc.Name) ? "计算项" : calc.Name),
                    ToolId = "Math.Expression",
                    InputIds = [.. referencedAlgorithms.Select(n => n.Id).Distinct(StringComparer.Ordinal)],
                    Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["expression"] = expression,
                        ["variables"] = variables,
                        ["variableAxes"] = axes
                    },
                    Enabled = calc.IsEnabled
                };
                _nodes.Add(math);
                statistics.AlgorithmCount++;
                return math;
            }

            /// <summary>区间增强（1–12）：Curve.SectionStatisticsEnhanced，参考点走原始算法节点、曲线走 Source/Filter。</summary>
            private GraphNode? BuildIntervalCalculationNode(
                GraphTableCalculationRow calc, LegacyCalculationTypeInfo info, GraphConversionStatistics statistics)
            {
                // 无参考点（没选点/没表达式）：老档案里这类非自定义区间计算项没有可偏移的原点，
                // 降级为非增强的绝对区间统计节点（对齐测试项 1-12 走 Curve.SectionStatistics 的口径）。
                if (!calc.Tokens.Any(token => token.IsVariable))
                {
                    return BuildNonEnhancedSectionStatistics(calc, info, statistics);
                }

                if (!TryResolveReferencePoint(calc, out string referenceId))
                {
                    return null;
                }

                string range = (calc.SelectRange ?? string.Empty).Trim();
                if (range.Length == 0)
                {
                    // 增强节点以参考点为原点做相对偏移统计，缺区间无法定位——按 RangeEmpty 报错跳过
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.RangeEmpty, calc.Name));
                    return null;
                }

                GraphNode algorithm = new()
                {
                    Id = NextId(),
                    Kind = NodeKind.Algorithm,
                    Name = UniqueName(NodeKind.Algorithm, string.IsNullOrWhiteSpace(calc.Name) ? "计算项" : calc.Name),
                    ToolId = "Curve.SectionStatisticsEnhanced",
                    InputIds = [referenceId, ResolveCurveInputId(calc.Curve)],
                    Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["axis"] = info.StatisticsAxis,
                        ["statistic"] = info.Statistic,
                        ["range"] = range
                    },
                    Enabled = calc.IsEnabled
                };
                _nodes.Add(algorithm);
                statistics.AlgorithmCount++;
                return algorithm;
            }

            /// <summary>查找值增强（14–17）：Curve.CoordinateEnhanced，targetValue 取选取范围首段下限（查找工具只认目标值）。</summary>
            private GraphNode? BuildLookupCalculationNode(
                GraphTableCalculationRow calc, LegacyCalculationTypeInfo info, GraphConversionStatistics statistics)
            {
                // 无参考点：非自定义查找类型没有可偏移的原点，降级为非增强的绝对最近点查找（对齐测试项 14-17 走 Curve.Interpolate）。
                if (!calc.Tokens.Any(token => token.IsVariable))
                {
                    return BuildNonEnhancedInterpolate(calc, info, statistics);
                }

                if (!TryResolveReferencePoint(calc, out string referenceId))
                {
                    return null;
                }

                string selectRange = (calc.SelectRange ?? string.Empty).Trim();
                if (!TryGetFirstRangeLow(selectRange, out double targetValue))
                {
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.RangeEmpty, calc.Name));
                    return null;
                }

                Dictionary<string, object?> parameters = new(StringComparer.Ordinal)
                {
                    ["queryAxis"] = info.QueryAxis,
                    ["targetValue"] = targetValue
                };

                GraphNode algorithm = new()
                {
                    Id = NextId(),
                    Kind = NodeKind.Algorithm,
                    Name = UniqueName(NodeKind.Algorithm, string.IsNullOrWhiteSpace(calc.Name) ? "计算项" : calc.Name),
                    ToolId = "Curve.CoordinateEnhanced",
                    InputIds = [referenceId, ResolveCurveInputId(calc.Curve)],
                    Parameters = parameters,
                    Enabled = calc.IsEnabled
                };
                _nodes.Add(algorithm);
                statistics.AlgorithmCount++;
                return algorithm;
            }

            /// <summary>
            /// 无参考点的区间计算（老档案兼容）：非增强 <c>Curve.SectionStatistics</c>，单曲线输入，
            /// range 取绝对选取区间；选取区间为空按 RangeEmpty 报错跳过。
            /// </summary>
            private GraphNode? BuildNonEnhancedSectionStatistics(
                GraphTableCalculationRow calc, LegacyCalculationTypeInfo info, GraphConversionStatistics statistics)
            {
                string range = (calc.SelectRange ?? string.Empty).Trim();
                if (range.Length == 0)
                {
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.RangeEmpty, calc.Name));
                    return null;
                }

                GraphNode algorithm = new()
                {
                    Id = NextId(),
                    Kind = NodeKind.Algorithm,
                    Name = UniqueName(NodeKind.Algorithm, string.IsNullOrWhiteSpace(calc.Name) ? "计算项" : calc.Name),
                    ToolId = "Curve.SectionStatistics",
                    InputIds = [ResolveCurveInputId(calc.Curve)],
                    Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["axis"] = info.StatisticsAxis,
                        ["statistic"] = info.Statistic,
                        ["range"] = range
                    },
                    Enabled = calc.IsEnabled
                };
                _nodes.Add(algorithm);
                statistics.AlgorithmCount++;
                return algorithm;
            }

            /// <summary>
            /// 无参考点的查找计算（老档案兼容）：非增强 <c>Curve.Interpolate</c>，单曲线输入，
            /// targetValue 取选取区间首段下限（查找工具只认目标值）；解析失败按 RangeEmpty 报错跳过。
            /// </summary>
            private GraphNode? BuildNonEnhancedInterpolate(
                GraphTableCalculationRow calc, LegacyCalculationTypeInfo info, GraphConversionStatistics statistics)
            {
                string selectRange = (calc.SelectRange ?? string.Empty).Trim();
                if (!TryGetFirstRangeLow(selectRange, out double targetValue))
                {
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.RangeEmpty, calc.Name));
                    return null;
                }

                Dictionary<string, object?> parameters = new(StringComparer.Ordinal)
                {
                    ["queryAxis"] = info.QueryAxis,
                    ["targetValue"] = targetValue
                };

                GraphNode algorithm = new()
                {
                    Id = NextId(),
                    Kind = NodeKind.Algorithm,
                    Name = UniqueName(NodeKind.Algorithm, string.IsNullOrWhiteSpace(calc.Name) ? "计算项" : calc.Name),
                    ToolId = "Curve.Interpolate",
                    InputIds = [ResolveCurveInputId(calc.Curve)],
                    Parameters = parameters,
                    Enabled = calc.IsEnabled
                };
                _nodes.Add(algorithm);
                statistics.AlgorithmCount++;
                return algorithm;
            }

            /// <summary>
            /// 解析增强/查找类型的参考点：取 Tokens 首个变量指向的测试行原始算法节点（不经校正，对齐老程序 XOriginValue/YOriginValue）。
            /// 无变量/参考行是平均值类型=ReferenceRowUnsupported；引用了计算项/不存在的行=CalculationChainUnsupported。均 Error 跳过本行。
            /// </summary>
            private bool TryResolveReferencePoint(GraphTableCalculationRow calc, out string referenceId)
            {
                referenceId = string.Empty;
                LegacyExpressionToken? firstVariable = calc.Tokens.FirstOrDefault(token => token.IsVariable);
                if (firstVariable is null)
                {
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.ReferenceRowUnsupported, calc.Name));
                    return false;
                }

                if (!_testNodes.TryGetValue(firstVariable.TestId, out (GraphTableTestItemRow Row, LegacyTestTypeInfo Info, GraphNode Algorithm) target))
                {
                    // 变量指向计算项/已舍弃行/空引用：计算项链不支持
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.CalculationChainUnsupported, calc.Name));
                    return false;
                }

                if (target.Info.Kind is LegacyTestKind.AverageX or LegacyTestKind.AverageY)
                {
                    // 平均值类型输出数值而非定位点，无法作坐标偏移参考点（老程序同样禁止）
                    _diagnostics.Add(GraphTableDiagnostic.Error(GraphTableDiagnosticCode.ReferenceRowUnsupported, calc.Name));
                    return false;
                }

                referenceId = target.Algorithm.Id;
                return true;
            }

            /// <summary>曲线输入 Id：有档案级滤波取滤波节点，否则取数据源（手动无滤波时只建 Source 不建 Filter）。</summary>
            private string ResolveCurveInputId(LegacyCurve curve)
            {
                string key = ToInputKey(curve);
                return _filters.TryGetValue(key, out GraphNode? filter)
                    ? filter.Id
                    : _sources[key].Id;
            }

            private static bool NeedsCalculationCorrection(GraphTableCalculationRow calc)
                => !calc.CompensationK.Equals(1.0d) || !calc.CompensationB.Equals(0.0d);

            private GraphNode BuildCalculationCorrection(GraphTableCalculationRow calc, GraphNode algorithm)
            {
                return new GraphNode
                {
                    Id = NextId(),
                    Kind = NodeKind.Correction,
                    Name = UniqueName(NodeKind.Correction, $"{calc.Name}·校正"),
                    ToolId = "Correct.Value",
                    InputIds = [algorithm.Id],
                    Parameters = new Dictionary<string, object?>(StringComparer.Ordinal)
                    {
                        ["mode"] = "Linear",
                        ["k"] = calc.CompensationK,
                        ["b"] = calc.CompensationB
                    },
                    Enabled = calc.IsEnabled
                };
            }

            /// <summary>
            /// 重建计算表达式：变量名按 (被引用行, 取值轴) 首次出现顺序分配；
            /// 被引用行沿其补偿轴的 K/B 以 <c>(A*K+B)</c> 烘焙（旧程序变量取的是补偿后的原始值）。
            /// </summary>
            private bool TryBuildExpression(
                GraphTableCalculationRow calc,
                out string expression,
                out Dictionary<string, string> variables,
                out Dictionary<string, string> axes,
                out List<GraphNode> referencedAlgorithms,
                out bool referenceFailed)
            {
                expression = string.Empty;
                variables = new(StringComparer.Ordinal);
                axes = new(StringComparer.Ordinal);
                referencedAlgorithms = [];
                referenceFailed = false;

                List<string> parts = [];
                Dictionary<(Guid, int), string> names = [];

                foreach (LegacyExpressionToken token in calc.Tokens)
                {
                    if (!token.IsVariable)
                    {
                        string text = token.Text ?? string.Empty;
                        if (string.IsNullOrWhiteSpace(text))
                        {
                            continue;
                        }

                        parts.Add(text);
                        continue;
                    }

                    if (!_testNodes.TryGetValue(token.TestId, out (GraphTableTestItemRow Row, LegacyTestTypeInfo Info, GraphNode Algorithm) target))
                    {
                        _diagnostics.Add(GraphTableDiagnostic.Error(
                            GraphTableDiagnosticCode.CalculationReferenceUnsupported,
                            calc.Name));
                        referenceFailed = true;
                        return false;
                    }

                    int axis = token.Axis is 1 or 2 ? token.Axis : 2;
                    if (token.Axis is 0 or 3)
                    {
                        _diagnostics.Add(GraphTableDiagnostic.Warning(
                            GraphTableDiagnosticCode.VariableAxisUnsupported,
                            calc.Name,
                            token.Axis.ToString(CultureInfo.InvariantCulture)));
                    }

                    (Guid, int) key = (token.TestId, axis);
                    if (!names.TryGetValue(key, out string? variable))
                    {
                        variable = LegacyVariableNaming.Get(names.Count);
                        names[key] = variable;
                        variables[variable] = target.Algorithm.Name;
                        axes[variable] = axis == 1 ? "X" : "Y";
                    }

                    if (!referencedAlgorithms.Contains(target.Algorithm))
                    {
                        referencedAlgorithms.Add(target.Algorithm);
                    }

                    parts.Add(BakeCompensation(variable, target.Row, target.Info, axis));
                }

                if (parts.Count == 0 || variables.Count == 0)
                {
                    return false;
                }

                expression = string.Concat(parts);
                if (string.IsNullOrWhiteSpace(expression))
                {
                    return false;
                }

                return true;
            }

            /// <summary>沿被引用行的补偿轴套上 <c>(v*K+B)</c>；拐点/极值行旧实现不补偿。</summary>
            private static string BakeCompensation(string variable, GraphTableTestItemRow row, LegacyTestTypeInfo info, int axis)
            {
                if (!info.SupportsJudge || !NeedsCorrection(row))
                {
                    return variable;
                }

                bool compensatedAxis = (axis == 2 && info.CompensatesY) || (axis == 1 && info.CompensatesX);
                if (!compensatedAxis)
                {
                    return variable;
                }

                string k = row.CompensationK.ToString("R", CultureInfo.InvariantCulture);
                string b = row.CompensationB.ToString("R", CultureInfo.InvariantCulture);
                return $"({variable}*{k}+{b})";
            }

            private string? ResolveOverallLevelSource()
            {
                if (_table.OverallLevelSourceTestId == Guid.Empty
                    || !_testOutputs.TryGetValue(_table.OverallLevelSourceTestId, out GraphNode? output))
                {
                    return null;
                }

                return output.Enabled ? output.Id : null;
            }

            private string UniqueOutputName(string? name, string fallback)
            {
                string baseName = string.IsNullOrWhiteSpace(name) ? fallback : name.Trim();
                if (string.IsNullOrWhiteSpace(name))
                {
                    _diagnostics.Add(GraphTableDiagnostic.Warning(GraphTableDiagnosticCode.EmptyName, fallback));
                }

                string unique = UniqueName(NodeKind.Output, baseName);
                if (!string.Equals(unique, baseName, StringComparison.Ordinal))
                {
                    _diagnostics.Add(GraphTableDiagnostic.Warning(GraphTableDiagnosticCode.DuplicateName, baseName));
                }

                return unique;
            }

            /// <summary>
            /// 按节点种类查重：同名只在「同一种类」之间算冲突。
            /// 老程序里一个测试项与一个计算项可以同名，拆成节点后它们分属计算项 / 输出项两个种类，
            /// 若沿用全局一张占用表，输出项会被无谓地加序号（原名给了计算项，输出项变成「xxx2」）。
            /// 只有输出项名称需要在全图唯一（GraphValidator 的测试项名校验），而输出项之间的
            /// 查重已由这里的 Output 分组保证。
            /// </summary>
            /// <param name="kind">节点种类（同名判定的作用域）</param>
            /// <param name="baseName">基础名</param>
            /// <returns>该种类下唯一的名称</returns>
            private string UniqueName(NodeKind kind, string baseName)
            {
                if (!_usedNames.TryGetValue(kind, out HashSet<string>? used))
                {
                    used = new HashSet<string>(StringComparer.Ordinal);
                    _usedNames[kind] = used;
                }

                string name = baseName;
                int suffix = 2;
                while (!used.Add(name))
                {
                    name = $"{baseName}{suffix}";
                    suffix++;
                }

                return name;
            }

            private string NextId() => $"n{_nextId++}";

            private static string ToInputKey(LegacyCurve curve) => curve switch
            {
                LegacyCurve.Go => "Go",
                LegacyCurve.Back => "Back",
                _ => "Total"
            };

            /// <summary>按最长路径分层：x = 40 + depth × 276，同层按创建顺序纵向排列。</summary>
            private void AssignLayout()
            {
                Dictionary<string, GraphNode> byId = _nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
                Dictionary<string, int> depth = new(StringComparer.Ordinal);

                int Resolve(GraphNode node, int guard)
                {
                    if (depth.TryGetValue(node.Id, out int cached))
                    {
                        return cached;
                    }

                    if (guard > _nodes.Count)
                    {
                        return 0;
                    }

                    int value = 0;
                    foreach (string inputId in node.InputIds)
                    {
                        if (byId.TryGetValue(inputId, out GraphNode? upstream))
                        {
                            value = Math.Max(value, Resolve(upstream, guard + 1) + 1);
                        }
                    }

                    depth[node.Id] = value;
                    return value;
                }

                foreach (GraphNode node in _nodes)
                {
                    Resolve(node, 0);
                }

                foreach (IGrouping<int, GraphNode> group in _nodes.GroupBy(n => depth[n.Id]).OrderBy(g => g.Key))
                {
                    int index = 0;
                    foreach (GraphNode node in group)
                    {
                        node.EditorX = OriginX + (group.Key * ColumnStep);
                        node.EditorY = OriginY + (index * RowStep);
                        index++;
                    }
                }
            }

            private void FillStatistics(GraphConversionStatistics statistics)
            {
                statistics.SourceCount = _nodes.Count(n => n.Kind == NodeKind.Source);
                statistics.FilterCount = _nodes.Count(n => n.Kind == NodeKind.InputAdapter);
                statistics.AlgorithmCount = _nodes.Count(n => n.Kind == NodeKind.Algorithm);
                statistics.CorrectionCount = _nodes.Count(n => n.Kind == NodeKind.Correction);
                statistics.OutputCount = _nodes.Count(n => n.Kind == NodeKind.Output);
                statistics.CurveOutputCount = _nodes.Count(n => n.Kind == NodeKind.PostOutput);
                statistics.PersistenceCount = _nodes.Count(n => n.Kind == NodeKind.Persistence);
            }
        }
    }
}
