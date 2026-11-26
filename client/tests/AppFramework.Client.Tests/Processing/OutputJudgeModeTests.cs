using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Geometry;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 输出节点判定口径（<see cref="OutputJudgeMode"/>）的执行语义护栏。
///
/// 为什么需要：老程序 <c>ArchiveHelp.flag</c> 有三种来源 —— 按范围判、拐点/极值恒 true、
/// 空范围恒 false（<c>IsValueInRange</c> 对空串返回 false）。新程序若一律按「空范围 = 未判定」
/// 处理，老程序判 NG 的项会导出成 N/A、老程序判 OK 的拐点项也会导出成 N/A，
/// 与老档案逐列对不上，总结果口径也跟着变。
/// </summary>
public sealed class OutputJudgeModeTests
{
    /// <summary>Y 最近 20 的点是 X=2（曲线 [0,1,2,3] / [0,10,20,31]）</summary>
    private const double LookupX = 2d;

    [Fact]
    public void Range_WithoutJudgeRange_StaysUnjudged()
    {
        // 新程序自己的口径：没有判定范围 = 未判定（界面「-」、导出 N/A、不影响总结果）
        TestItemResult item = Execute(BuildGraph(OutputJudgeMode.Range, judgeRange: null));

        Assert.Equal(LookupX, item.Marker!.Value.X);
        Assert.False(item.IsJudged);
        Assert.True(item.IsOk);
    }

    [Fact]
    public void RangeRequired_WithoutJudgeRange_FailsAsNg()
    {
        // 老程序 XByY 类：角度范围为空 → IsValueInRange 返回 false → NG（不是 N/A）
        TestItemResult item = Execute(BuildGraph(OutputJudgeMode.RangeRequired, judgeRange: null));

        Assert.True(item.IsJudged);
        Assert.False(item.IsOk);
    }

    [Theory]
    [InlineData("[1,3]", true)]
    [InlineData("[10,20]", false)]
    public void RangeRequired_WithJudgeRange_JudgesTheConfiguredAxis(string judgeRange, bool expectedOk)
    {
        // 范围存在时仍按范围判（判定轴是 X，判补偿后的角度）
        TestItemResult item = Execute(BuildGraph(OutputJudgeMode.RangeRequired, judgeRange));

        Assert.True(item.IsJudged);
        Assert.Equal(expectedOk, item.IsOk);
    }

    [Fact]
    public void AlgorithmOk_IgnoresRangeAndLevels()
    {
        // 老程序拐点/极值类：算出来就算通过，等级恒空（flag=true、level=""）
        List<LevelRule> levels = [new() { LevelName = "A", JudgeRange = "[0,1]" }];
        TestItemResult item = Execute(BuildGraph(
            OutputJudgeMode.AlgorithmOk, judgeRange: "[100,200]", levels: levels));

        Assert.True(item.IsJudged);
        Assert.True(item.IsOk);
        Assert.Null(item.Level);
        Assert.Equal(LookupX, item.Marker!.Value.X);
    }

    /// <summary>源（Go）→ 坐标取值（由 Y=19 查最近点，输出该点 X/Y）→ 输出节点（判定口径可变）。</summary>
    private static ProcessingGraphDefinition BuildGraph(
        OutputJudgeMode mode, string? judgeRange, List<LevelRule>? levels = null)
    {
        ProcessingGraphDefinition graph = new();
        graph.Nodes.Add(new GraphNode
        {
            Id = "src",
            Kind = NodeKind.Source,
            Name = "Go",
            InputKey = "Go"
        });
        graph.Nodes.Add(new GraphNode
        {
            Id = "lookup",
            Kind = NodeKind.Algorithm,
            Name = "坐标取值",
            ToolId = "Curve.Interpolate",
            InputIds = ["src"],
            Parameters =
            {
                ["queryAxis"] = "Y",
                ["targetValue"] = 19d
            }
        });
        graph.Nodes.Add(new GraphNode
        {
            Id = "out",
            Kind = NodeKind.Output,
            Name = "Z0",
            InputIds = ["lookup"],
            JudgeAxis = JudgeAxis.X,
            JudgeRange = judgeRange,
            JudgeMode = mode,
            Levels = levels ?? []
        });
        return graph;
    }

    private static TestItemResult Execute(ProcessingGraphDefinition graph)
    {
        DataProcessingToolRegistry registry = new();
        registry.Register(new GetCoordinateTool());

        GraphExecutionResult execution = new ProcessingGraphEngine(registry).Execute(
            graph,
            new Dictionary<string, CurveData>(StringComparer.Ordinal)
            {
                ["Go"] = new CurveData([0, 1, 2, 3], [0, 10, 20, 31])
            });

        return Assert.Single(execution.ItemResults);
    }
}
