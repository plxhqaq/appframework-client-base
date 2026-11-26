using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Geometry;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 输出项「标注点来源」溯源（<see cref="TestItemResult.MarkerSourceToolId"/>）的执行语义护栏。
///
/// 为什么值得测：老结构图表只给「拐点 / 局部峰谷」打点，判定依据是产出该标注点的
/// <b>上游算法节点 ToolId</b>（<c>Curve.InflectionPoint</c> / <c>Curve.LocalExtrema</c>）。
/// 这条链路一旦断（例如把数据源/输入适配器的 ToolId 当成测试类型，或整段留空），
/// 导出的老结构图就会要么满图都是点、要么一个点都没有，与老程序截图对不上。
/// </summary>
public sealed class MarkerSourceToolIdTests
{
    [Fact]
    public void Execute_PointItem_CarriesUpstreamAlgorithmToolId()
    {
        // 源 → 坐标取值（算法 Curve.Interpolate）→ 输出：标注点由该算法产出
        TestItemResult item = Execute(BuildGraph(includeAdapter: false));

        Assert.NotNull(item.Marker);
        Assert.Equal("Curve.Interpolate", item.MarkerSourceToolId);
    }

    [Fact]
    public void Execute_SkipsSourceAndAdapterHops()
    {
        // 源 → 滤波（输入适配器）→ 坐标取值 → 输出：中间节点不声明测试类型，必须继续往上游找
        TestItemResult item = Execute(BuildGraph(includeAdapter: true));

        Assert.NotNull(item.Marker);
        Assert.Equal("Curve.Interpolate", item.MarkerSourceToolId);
    }

    /// <summary>源（Go）→〔输入适配器〕→ 坐标取值（由 Y=19 查最近点）→ 输出。</summary>
    private static ProcessingGraphDefinition BuildGraph(bool includeAdapter)
    {
        ProcessingGraphDefinition graph = new();
        graph.Nodes.Add(new GraphNode
        {
            Id = "src",
            Kind = NodeKind.Source,
            Name = "Go",
            InputKey = "Go"
        });

        string lookupInput = "src";
        if (includeAdapter)
        {
            graph.Nodes.Add(new GraphNode
            {
                Id = "filter",
                Kind = NodeKind.InputAdapter,
                Name = "滤波",
                ToolId = "Filter.LowPass",
                InputIds = ["src"],
                Parameters = { ["alpha"] = 0.5d, ["times"] = 1d }
            });
            lookupInput = "filter";
        }

        graph.Nodes.Add(new GraphNode
        {
            Id = "lookup",
            Kind = NodeKind.Algorithm,
            Name = "坐标取值",
            ToolId = "Curve.Interpolate",
            InputIds = [lookupInput],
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
            JudgeAxis = JudgeAxis.X
        });
        return graph;
    }

    private static TestItemResult Execute(ProcessingGraphDefinition graph)
    {
        DataProcessingToolRegistry registry = new();
        registry.Register(new GetCoordinateTool());
        registry.Register(new LowPassFilterTool());

        GraphExecutionResult execution = new ProcessingGraphEngine(registry).Execute(
            graph,
            new Dictionary<string, CurveData>(StringComparer.Ordinal)
            {
                ["Go"] = new CurveData([0, 1, 2, 3], [0, 10, 20, 31])
            });

        return Assert.Single(execution.ItemResults);
    }
}
