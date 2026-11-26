using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Expression;
using AppFramework.Data.Processing.Tools.Geometry;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 数学表达式工具（<c>Math.Expression</c>）的求值护栏。
///
/// 语义契约：变量名在编译前必须声明进 <c>ExpressionContext</c>——Flee 的 dynamic 编译在 Build 期
/// 就要解析标识符，只按表达式文本编译、等到求值前才写 <c>Context.Variables</c> 会直接抛
/// “Could not find a field or property”，表现为编辑器校验通过但运行时节点无输出。
/// 另外编译缓存键必须包含变量名/类型集合：同一表达式文本在不同变量名下复用已编译实例会读到从未赋值的旧变量。
/// </summary>
public sealed class MathExpressionToolTests
{
    private static ToolExecutionContext Context(
        Dictionary<string, object?> parameters,
        params (string Name, NodeOutput Output)[] inputs)
    {
        List<NodeOutput> outputs = [];
        List<string> names = [];
        foreach ((string name, NodeOutput output) in inputs)
        {
            names.Add(name);
            outputs.Add(output);
        }

        return new ToolExecutionContext(outputs, names, parameters, "±5N.mm");
    }

    private static Dictionary<string, object?> Lookup(string a, string b) => new()
    {
        ["expression"] = "abs(A-B)",
        ["variables"] = new Dictionary<string, object?> { ["A"] = a, ["B"] = b },
        ["variableAxes"] = new Dictionary<string, object?> { ["A"] = "X", ["B"] = "X" },
    };

    [Fact]
    public void ScalarPoints_TwoVariables_EvaluatesExpression()
    {
        // 与「新建档案2」同形：两个坐标取值节点的点，按 X 轴折算标量后相减
        ToolResult result = new MathExpressionTool().Execute(
            Context(
                Lookup("-5N.mm", "5N.mm"),
                ("-5N.mm", new NodeOutput { Value = -12.25, Points = [new CurvePoint(-12.25, -5)] }),
                ("5N.mm", new NodeOutput { Value = 13.75, Points = [new CurvePoint(13.75, 5)] })));

        Assert.True(result.IsSuccess, result.Error);
        Assert.True(result.Value.HasValue);
        Assert.Equal(26d, result.Value.Value, 6);
    }

    [Fact]
    public void SameExpression_DifferentVariableNames_IsolatedByCacheKey()
    {
        // 同一表达式文本、不同变量名：编译缓存键须含变量名集合，否则命中上一份编译实例读到未赋值变量
        MathExpressionTool tool = new();

        ToolResult first = tool.Execute(
            Context(
                Lookup("-5N.mm", "5N.mm"),
                ("-5N.mm", new NodeOutput { Points = [new CurvePoint(-12.25, -5)] }),
                ("5N.mm", new NodeOutput { Points = [new CurvePoint(13.75, 5)] })));
        Assert.True(first.IsSuccess, first.Error);

        Dictionary<string, object?> other = new()
        {
            ["expression"] = "abs(A-B)",
            ["variables"] = new Dictionary<string, object?> { ["A"] = "左", ["B"] = "右" },
            ["variableAxes"] = new Dictionary<string, object?> { ["A"] = "X", ["B"] = "X" },
        };
        ToolResult second = tool.Execute(
            Context(
                other,
                ("左", new NodeOutput { Points = [new CurvePoint(3, 1)] }),
                ("右", new NodeOutput { Points = [new CurvePoint(10, 2)] })));

        Assert.True(second.IsSuccess, second.Error);
        Assert.True(second.Value.HasValue);
        Assert.Equal(7d, second.Value.Value, 6);
    }

    [Fact]
    public void CurveVariables_PointWiseEvaluation_ProducesCurve()
    {
        // 曲线变量不走数组操作时逐点求值：A 取 Y 轴（默认），表达式 A*2 输出同长度曲线
        Dictionary<string, object?> parameters = new()
        {
            ["expression"] = "A*2",
            ["variables"] = new Dictionary<string, object?> { ["A"] = "Go" },
        };

        ToolResult result = new MathExpressionTool().Execute(
            Context(parameters, ("Go", new NodeOutput { Curve = new CurveData([0, 1, 2], [1, 2, 3]) })));

        Assert.True(result.IsSuccess, result.Error);
        CurveData curve = Assert.IsType<CurveData>(result.OutputCurve);
        Assert.Equal([2d, 4d, 6d], curve.Y);
    }

    [Fact]
    public void GraphChain_LookupPointsFeedExpression_EndToEndOutputs()
    {
        // 与「新建档案2」同构：源 → 两个坐标取值（由 Y 查 X）→ 数学表达式 abs(A-B) → 输出
        DataProcessingToolRegistry registry = new();
        registry.Register(new GetCoordinateTool());
        registry.Register(new MathExpressionTool());

        ProcessingGraphDefinition graph = new()
        {
            Nodes =
            [
                new GraphNode { Id = "s1", Kind = NodeKind.Source, Name = "Back", InputKey = "Back" },
                new GraphNode
                {
                    Id = "a1", Kind = NodeKind.Algorithm, Name = "-5N.mm", ToolId = "Curve.Interpolate",
                    InputIds = ["s1"],
                    Parameters = new() { ["queryAxis"] = "Y", ["targetValue"] = -5d }
                },
                new GraphNode
                {
                    Id = "a2", Kind = NodeKind.Algorithm, Name = "5N.mm", ToolId = "Curve.Interpolate",
                    InputIds = ["s1"],
                    Parameters = new() { ["queryAxis"] = "Y", ["targetValue"] = 5d }
                },
                new GraphNode
                {
                    Id = "m1", Kind = NodeKind.Algorithm, Name = "±5N.mm", ToolId = "Math.Expression",
                    InputIds = ["a1", "a2"],
                    Parameters = new()
                    {
                        ["expression"] = "abs(A-B)",
                        ["variables"] = new Dictionary<string, object?> { ["A"] = "-5N.mm", ["B"] = "5N.mm" },
                        ["variableAxes"] = new Dictionary<string, object?> { ["A"] = "X", ["B"] = "X" }
                    }
                },
                new GraphNode
                {
                    Id = "o1", Kind = NodeKind.Output, Name = "±5N.mm2", InputIds = ["m1"], SortNumber = 1
                }
            ]
        };

        GraphExecutionResult execution = new ProcessingGraphEngine(registry).Execute(
            graph,
            new Dictionary<string, CurveData>(StringComparer.Ordinal)
            {
                // X=角度，Y=扭矩：-5 命中 X=0，+5 命中 X=2
                ["Back"] = new CurveData([0, 1, 2, 3], [-5, 0, 5, 10])
            });

        TestItemResult item = Assert.Single(execution.ItemResults);
        Assert.True(item.IsSuccess, item.Error);
        Assert.True(item.Value.HasValue);
        Assert.Equal(2d, item.Value.Value, 6);
    }
}
