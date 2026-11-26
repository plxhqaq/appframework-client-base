using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Correction;
using AppFramework.Data.Processing.Tools.Filters;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 滤波工具「禁用 = 不滤波、数据直通下一环」的语义护栏。
///
/// 为什么滤波要走和校正一样的直通口径：老程序与新程序的运行轮次.csv 里可能存的就是已经滤过波的曲线，
/// 批量导出若再滤一遍就是二次滤波；而「禁用即从有效图剔除」会让下游整串静默退出，
/// 现场只会看到「一关滤波，整条链就没结果」。
/// 口径唯一来源：<see cref="GraphEffectiveView.IsPassThrough"/>（引擎执行、校验器、画布连线观感共用）。
/// </summary>
public sealed class FilterPassThroughTests
{
    [Fact]
    public void DisabledFilter_ForwardsUpstreamPayloadUnchanged()
    {
        // 一阶低通（alpha=0.5）若执行会把 [10,20,30] 改成 [10,15,22.5]；禁用后下游只能看到原始值
        ProcessingGraphDefinition graph = BuildGraph(filterEnabled: false, sourceEnabled: true);

        GraphExecutionResult execution = Execute(graph);

        NodeExecutionResult filter = Assert.Single(execution.NodeResults, r => r.NodeId == "filter");
        Assert.True(filter.IsSuccess, filter.Error);
        Assert.Equal(new double[] { 10, 20, 30 }, filter.Output!.Curve!.Y);

        NodeExecutionResult tail = Assert.Single(execution.NodeResults, r => r.NodeId == "tail");
        Assert.True(tail.IsSuccess, tail.Error);
        Assert.Equal(new double[] { 110, 120, 130 }, tail.Output!.Curve!.Y);
    }

    [Fact]
    public void EnabledFilter_StillAppliesItsOwnParameters()
    {
        // 对照组：启用时滤波照常生效（[10,15,22.5]，再 +100 → [110,115,122.5]）
        ProcessingGraphDefinition graph = BuildGraph(filterEnabled: true, sourceEnabled: true);

        GraphExecutionResult execution = Execute(graph);

        NodeExecutionResult tail = Assert.Single(execution.NodeResults, r => r.NodeId == "tail");
        Assert.True(tail.IsSuccess, tail.Error);
        Assert.Equal(new double[] { 110, 115, 122.5 }, tail.Output!.Curve!.Y);
    }

    [Fact]
    public void DisabledFilter_NeitherBreaksValidationNorRaisesDisabledNotice()
    {
        // 直通节点自身配置不参与执行，也不该被当成「断流」提示（否则状态栏会挂一条误导性黄字）
        ProcessingGraphDefinition graph = BuildGraph(filterEnabled: false, sourceEnabled: true);
        DataProcessingToolRegistry registry = CreateRegistry();

        Assert.Empty(GraphValidator.ValidateDetailed(
            graph, toolId => string.IsNullOrWhiteSpace(toolId) ? null : registry.Get(toolId)));
        Assert.Empty(GraphValidator.CollectDisabledNotices(graph));

        // 口径自检：滤波与校正一样属直通，数据源禁用照旧从有效图剔除
        Assert.True(GraphEffectiveView.IsPassThrough(graph.Nodes[1]));
        Assert.False(GraphEffectiveView.IsPassThrough(graph.Nodes[0]));
        Assert.True(GraphEffectiveView.IsFilterNode(graph.Nodes[1]));
    }

    [Fact]
    public void DisabledFilter_WithoutActiveUpstream_StillLeavesTheGraph()
    {
        // 上游数据源也禁用时，直通节点没有可转发的东西：连同下游一起退出，不留「执行成功但空输出」的假结果
        ProcessingGraphDefinition graph = BuildGraph(filterEnabled: false, sourceEnabled: false);

        GraphExecutionResult execution = Execute(graph);

        Assert.DoesNotContain(execution.NodeResults, r => r.NodeId is "filter" or "tail");
    }

    [Fact]
    public void CountAndDisableFilters_OnlyTouchesFilterAdapters()
    {
        // 批量导出前的提醒口径：只认输入适配器分区里的滤波工具；多上游合一的 Curve.Merge 不具「原样转发」语义
        ProcessingGraphDefinition graph = BuildGraph(filterEnabled: true, sourceEnabled: true);
        graph.Nodes.Add(new GraphNode
        {
            Id = "merge",
            Kind = NodeKind.InputAdapter,
            Name = "曲线合并",
            ToolId = "Curve.Merge",
            InputIds = ["src"]
        });

        Assert.Equal(1, GraphEffectiveView.CountEnabledFilters(graph));

        Assert.Equal(1, GraphEffectiveView.DisableFilters(graph));
        Assert.False(Assert.Single(graph.Nodes, n => n.Id == "filter").Enabled);
        Assert.True(Assert.Single(graph.Nodes, n => n.Id == "merge").Enabled);

        // 已全部禁用后不再计数（提醒「不存在或已全部禁用就不弹窗」靠这一条）
        Assert.Equal(0, GraphEffectiveView.CountEnabledFilters(graph));
    }

    [Fact]
    public void CountEnabledFilters_IgnoresFiltersOnDisabledBranches()
    {
        // 源头已禁用的支路本就不会执行：不该因为它的滤波还开着就弹二次滤波提醒
        ProcessingGraphDefinition graph = BuildGraph(filterEnabled: true, sourceEnabled: false);

        Assert.Equal(0, GraphEffectiveView.CountEnabledFilters(graph));
    }

    [Fact]
    public void CountAndDisableProcessors_AlsoCoversCorrectionNodes()
    {
        // 老程序存盘曲线已含平滑（ProcessCurveSmoothing）+ 变位（Process_PositionOffSet）：
        // 批量导出前提醒的范围必须是「滤波 + 校正」，只提醒滤波会让校正节点再跑一遍造成二次变位
        ProcessingGraphDefinition graph = BuildGraph(filterEnabled: true, sourceEnabled: true);

        Assert.Equal(2, GraphEffectiveView.CountEnabledProcessors(graph)); // filter + tail
        Assert.True(GraphEffectiveView.IsProcessorNode(Assert.Single(graph.Nodes, n => n.Id == "tail")));

        Assert.Equal(2, GraphEffectiveView.DisableProcessors(graph));
        Assert.All(graph.Nodes.Where(n => n.Id is "filter" or "tail"), node => Assert.False(node.Enabled));
        Assert.Equal(0, GraphEffectiveView.CountEnabledProcessors(graph));
    }

    /// <summary>
    /// 源（Go）→ 一阶低通（可切换启用；alpha=0.5）→ 尾校正（Offset +100），
    /// 尾级的输出就是「首级到底滤了没有」的直接证据。
    /// </summary>
    private static ProcessingGraphDefinition BuildGraph(bool filterEnabled, bool sourceEnabled)
    {
        ProcessingGraphDefinition graph = new();
        graph.Nodes.Add(new GraphNode
        {
            Id = "src",
            Kind = NodeKind.Source,
            Name = "Go",
            InputKey = "Go",
            Enabled = sourceEnabled
        });
        graph.Nodes.Add(new GraphNode
        {
            Id = "filter",
            Kind = NodeKind.InputAdapter,
            Name = "滤波",
            ToolId = "Filter.LowPass",
            InputIds = ["src"],
            Enabled = filterEnabled,
            Parameters =
            {
                ["alpha"] = 0.5d,
                ["times"] = 1
            }
        });
        graph.Nodes.Add(new GraphNode
        {
            Id = "tail",
            Kind = NodeKind.Correction,
            Name = "尾校正",
            ToolId = "Correct.Curve",
            InputIds = ["filter"],
            Parameters =
            {
                ["mode"] = "Offset",
                ["b"] = 100d,
                ["xMode"] = "None"
            }
        });
        return graph;
    }

    private static GraphExecutionResult Execute(ProcessingGraphDefinition graph)
    {
        return new ProcessingGraphEngine(CreateRegistry()).Execute(
            graph,
            new Dictionary<string, CurveData>(StringComparer.Ordinal)
            {
                ["Go"] = new CurveData([0, 1, 2], [10, 20, 30])
            });
    }

    private static DataProcessingToolRegistry CreateRegistry()
    {
        DataProcessingToolRegistry registry = new();
        registry.Register(new LowPassFilterTool());
        registry.Register(new CurveCorrectionTool());
        return registry;
    }
}
