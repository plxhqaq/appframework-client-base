using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Geometry;
using AppFramework.Service.Profile.Serialization;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 坐标取值（<c>Curve.Interpolate</c>）与坐标取值增强（<c>Curve.CoordinateEnhanced</c>）的查询轴语义护栏。
///
/// 语义契约：<c>queryAxis</c> 是「查询轴」= 目标值所在的轴，输出恒为另一轴——
/// Y = 由 Y 查 X 输出 X，X = 由 X 查 Y 输出 Y。此前该参数表示「输出轴」，界面显示与实际查找轴正好相反；
/// 且查找工具不应接受 <c>range</c> 限定（限定区间只属区间统计工具），存量参数里的 range 必须被忽略而不是报错。
/// 纯内存、确定性，不依赖 UI/数据库。
/// </summary>
public sealed class GetCoordinateToolTests
{
    /// <summary>X 与 Y 不同斜率，保证「查哪个轴」可以用结果值区分出来。</summary>
    private static CurveData SampleCurve() => new([0, 1, 2, 3], [0, 10, 20, 31]);

    private static ToolExecutionContext Context(CurveData curve, Dictionary<string, object?> parameters,
        params NodeOutput[] references)
    {
        List<NodeOutput> inputs = [.. references, new NodeOutput { Curve = curve }];
        return new ToolExecutionContext(inputs, ["ref", "curve"], parameters, "坐标取值");
    }

    [Fact]
    public void Interpolate_QueryAxisY_FindsNearestOnY_OutputsX()
    {
        ToolResult result = new GetCoordinateTool().Execute(
            Context(SampleCurve(), new() { ["queryAxis"] = "Y", ["targetValue"] = 19d }));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2d, result.Value); // Y 最近点 Y=20 → 输出该点 X=2
        CurvePoint point = Assert.Single(result.Points!);
        Assert.Equal(2d, point.X);
        Assert.Equal(20d, point.Y);
    }

    [Fact]
    public void Interpolate_QueryAxisX_FindsNearestOnX_OutputsY()
    {
        ToolResult result = new GetCoordinateTool().Execute(
            Context(SampleCurve(), new() { ["queryAxis"] = "X", ["targetValue"] = 1.1d }));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(10d, result.Value); // X 最近点 X=1 → 输出该点 Y=10
    }

    [Fact]
    public void Interpolate_LegacyRangeParameter_IsIgnored()
    {
        // 存量档案里可能残留 range；查找工具只认目标值，不能因区间为空/无命中而失败
        ToolResult result = new GetCoordinateTool().Execute(
            Context(SampleCurve(), new()
            {
                ["queryAxis"] = "Y",
                ["targetValue"] = 19d,
                ["range"] = "[100,200]"
            }));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2d, result.Value);
    }

    [Fact]
    public void CoordinateEnhanced_QueryAxisY_OffsetsTargetByReferenceY()
    {
        NodeOutput reference = new() { Points = [new CurvePoint(1, 10)] };

        ToolResult result = new GetCoordinateEnhancedTool().Execute(
            Context(SampleCurve(), new() { ["queryAxis"] = "Y", ["targetValue"] = 10d }, reference));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2d, result.Value); // 目标 Y = 参考点 Y(10) + 10 = 20 → 输出 X=2
    }

    [Fact]
    public void CoordinateEnhanced_QueryAxisX_OffsetsTargetByReferenceX()
    {
        NodeOutput reference = new() { Points = [new CurvePoint(1, 10)] };

        ToolResult result = new GetCoordinateEnhancedTool().Execute(
            Context(SampleCurve(), new() { ["queryAxis"] = "X", ["targetValue"] = 2d }, reference));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(31d, result.Value); // 目标 X = 参考点 X(1) + 2 = 3 → 输出 Y=31
    }

    [Fact]
    public void CoordinateEnhanced_LegacyRangeParameter_IsIgnored()
    {
        NodeOutput reference = new() { Points = [new CurvePoint(1, 10)] };

        ToolResult result = new GetCoordinateEnhancedTool().Execute(
            Context(SampleCurve(), new()
            {
                ["queryAxis"] = "Y",
                ["targetValue"] = 10d,
                ["range"] = "[-1,1]"
            }, reference));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(2d, result.Value);
    }

    [Fact]
    public void GraphDefinition_V1_MigratesQueryAxisToTargetAxis_AndDropsRange()
    {
        // 存量档案：v1 的 queryAxis 表示输出轴（"X" = 由 Y 查 X），且带已废弃的 range
        const string legacyJson = """
        {
          "version": 1,
          "nodes": [
            {
              "id": "n1",
              "kind": "Algorithm",
              "name": "由Y查X",
              "toolId": "Curve.Interpolate",
              "parameters": { "queryAxis": "X", "targetValue": 2.0, "range": "[1,2]" }
            },
            {
              "id": "n2",
              "kind": "Algorithm",
              "name": "由X查Y",
              "toolId": "Curve.CoordinateEnhanced",
              "parameters": { "queryAxis": "Y", "targetValue": 1.0 }
            },
            {
              "id": "n3",
              "kind": "Algorithm",
              "name": "区间统计",
              "toolId": "Curve.SectionStatistics",
              "parameters": { "axis": "Y", "range": "[1,2]" }
            }
          ]
        }
        """;

        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            ProfileJson.Deserialize<ProcessingGraphDefinition>(legacyJson));

        Assert.Equal(ProcessingGraphDefinition.CurrentVersion, graph.Version);

        GraphNode lookupXByY = graph.Nodes[0];
        Assert.Equal("Y", lookupXByY.Parameters["queryAxis"]);
        Assert.False(lookupXByY.Parameters.ContainsKey("range"));

        GraphNode lookupYByX = graph.Nodes[1];
        Assert.Equal("X", lookupYByX.Parameters["queryAxis"]);

        // 非查找类工具的 range 是区间统计的正常参数，迁移不得误删
        GraphNode statistics = graph.Nodes[2];
        Assert.Equal("[1,2]", statistics.Parameters["range"]);
    }

    [Fact]
    public void GraphDefinition_Migration_IsIdempotent()
    {
        ProcessingGraphDefinition original = new();
        original.Nodes.Add(new GraphNode
        {
            Id = "n1",
            ToolId = "Curve.Interpolate",
            Parameters = new() { ["queryAxis"] = "X", ["targetValue"] = 2.0 }
        });

        // 已有图（Version = 当前版本）往返一次不应再翻转
        ProcessingGraphDefinition roundTrip = Assert.IsType<ProcessingGraphDefinition>(
            ProfileJson.Deserialize<ProcessingGraphDefinition>(ProfileJson.Serialize(original)));

        Assert.Equal(ProcessingGraphDefinition.CurrentVersion, roundTrip.Version);
        Assert.Equal("X", roundTrip.Nodes[0].Parameters["queryAxis"]);
    }
}
