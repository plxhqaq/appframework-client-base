using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Correction;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 校正工具「禁用 = 不校正、数据直通下一环」的语义护栏。
///
/// 为什么单独立一条规则：校正工具只起校正作用（既不产数据也不做判定），现场关掉它的预期是
/// 「这一轮不校正」，而不是「这条链没结果」。若沿用其它分区的「禁用即从有效图剔除」口径，
/// 下游会因入边全断一并退出，表现为「关一个校正开关，整条链静默无结果」。
/// 口径唯一来源：<see cref="GraphEffectiveView.IsPassThrough"/>（引擎执行、校验器、编辑器连线观感共用）。
/// </summary>
public sealed class CorrectionPassThroughTests
{
    [Fact]
    public void DisabledCorrection_ForwardsUpstreamPayloadUnchanged()
    {
        // 首级校正禁用（若执行会 ×2+1）：下游只能看到原始 10/20/30，再叠加自己的 +100
        ProcessingGraphDefinition graph = BuildGraph(correctionEnabled: false, sourceEnabled: true);

        GraphExecutionResult execution = Execute(graph);

        NodeExecutionResult correction = Assert.Single(execution.NodeResults, r => r.NodeId == "corr");
        Assert.True(correction.IsSuccess, correction.Error);
        Assert.Equal(new double[] { 10, 20, 30 }, correction.Output!.Curve!.Y);

        NodeExecutionResult tail = Assert.Single(execution.NodeResults, r => r.NodeId == "tail");
        Assert.True(tail.IsSuccess, tail.Error);
        Assert.Equal(new double[] { 110, 120, 130 }, tail.Output!.Curve!.Y);
        // X 轴同样未被校正（xMode=Linear 未生效）
        Assert.Equal(new double[] { 0, 1, 2 }, tail.Output!.Curve!.X);
    }

    [Fact]
    public void EnabledCorrection_StillAppliesItsOwnParameters()
    {
        // 对照组：启用时校正照常生效（×2+1 → 21/41/61，再 +100 → 121/141/161）
        ProcessingGraphDefinition graph = BuildGraph(correctionEnabled: true, sourceEnabled: true);

        GraphExecutionResult execution = Execute(graph);

        NodeExecutionResult tail = Assert.Single(execution.NodeResults, r => r.NodeId == "tail");
        Assert.True(tail.IsSuccess, tail.Error);
        Assert.Equal(new double[] { 121, 141, 161 }, tail.Output!.Curve!.Y);
        Assert.Equal(new double[] { 1, 3, 5 }, tail.Output!.Curve!.X);
    }

    [Fact]
    public void DisabledCorrection_NeitherBreaksValidationNorRaisesDisabledNotice()
    {
        // 直通节点的自身配置不参与执行，也不该被当成「断流」提示：否则状态栏会挂一条误导性的黄字
        ProcessingGraphDefinition graph = BuildGraph(correctionEnabled: false, sourceEnabled: true);
        DataProcessingToolRegistry registry = CreateRegistry();

        Assert.Empty(GraphValidator.ValidateDetailed(
            graph, toolId => string.IsNullOrWhiteSpace(toolId) ? null : registry.Get(toolId)));
        Assert.Empty(GraphValidator.CollectDisabledNotices(graph));

        // 口径自检：只有「禁用 + 校正」才算直通，其它分区的禁用照旧从有效图剔除
        Assert.True(GraphEffectiveView.IsPassThrough(graph.Nodes[1]));
        Assert.False(GraphEffectiveView.IsPassThrough(graph.Nodes[0]));
        Assert.False(GraphEffectiveView.IsPassThrough(graph.Nodes[2]));
    }

    [Fact]
    public void DisabledCorrection_WithoutActiveUpstream_StillLeavesTheGraph()
    {
        // 上游数据源也禁用时，直通节点没有可转发的东西：连同下游一起退出，不留「执行成功但空输出」的假结果
        ProcessingGraphDefinition graph = BuildGraph(correctionEnabled: false, sourceEnabled: false);

        GraphExecutionResult execution = Execute(graph);

        Assert.DoesNotContain(execution.NodeResults, r => r.NodeId is "corr" or "tail");
    }

    /// <summary>
    /// 源（Go）→ 曲线校正（可切换启用；Linear ×2+1）→ 尾校正（Offset +100），
    /// 尾级的输出就是「首级到底校正了没有」的直接证据。
    /// </summary>
    private static ProcessingGraphDefinition BuildGraph(bool correctionEnabled, bool sourceEnabled)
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
            Id = "corr",
            Kind = NodeKind.Correction,
            Name = "曲线校正",
            ToolId = "Correct.Curve",
            InputIds = ["src"],
            Enabled = correctionEnabled,
            Parameters =
            {
                ["mode"] = "Linear",
                ["k"] = 2d,
                ["b"] = 1d,
                ["xMode"] = "Linear",
                ["xK"] = 2d,
                ["xB"] = 1d
            }
        });
        graph.Nodes.Add(new GraphNode
        {
            Id = "tail",
            Kind = NodeKind.Correction,
            Name = "尾校正",
            ToolId = "Correct.Curve",
            InputIds = ["corr"],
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
        registry.Register(new CurveCorrectionTool());
        return registry;
    }
}
