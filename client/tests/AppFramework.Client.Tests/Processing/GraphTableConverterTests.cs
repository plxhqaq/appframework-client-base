using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Legacy;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Correction;
using AppFramework.Data.Processing.Tools.Expression;
using AppFramework.Data.Processing.Tools.Filters;
using AppFramework.Data.Processing.Tools.Geometry;
using AppFramework.Data.Processing.Tools.Inflection;
using AppFramework.Data.Processing.Tools.Output;
using AppFramework.Data.Processing.Tools.Persistence;
using AppFramework.Data.Processing.Tools.Python;
using AppFramework.Data.Processing.Tools.Statistics;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// 表格 → 数据链图（<see cref="GraphTableConverter"/>）的语义护栏，重点是老档案的「档案级滤波」。
///
/// 为什么值得测：老程序的 <c>SmoothFilterType/Times/WindowSize/Alpha/CutoffFrequency</c> 是档案级参数，
/// 在采集完成后统一对去程/回程曲线应用；新程序里 FilterSettings 已废弃、滤波只能存在于数据链中。
/// 因此导入必须为每个「被表格实际使用的数据源」各生成一个 InputAdapter 滤波节点，并把该源的所有
/// 下游改接到滤波节点之后——漏掉这一步，整份档案的判定结果都会与老程序不一致，且现场无从对比。
/// 其余断言逐条锁定旧测试类型到新算法参数的映射（轴/统计项/区间/判定轴），以及计算项的变量命名与
/// 补偿烘焙；最后用真实工具注册表跑 <see cref="GraphValidator.ValidateDetailed"/> 断言零错误。
///
/// 说明：计划中的 <c>GraphEditorViewModelReplaceGraphTests</c> 降级到这里——本测试工程不引用主工程
/// （WPF），无法构造编辑器 VM；整图替换的安全性由「生成结果必须通过真实工具校验 + 节点 Id 唯一 +
/// 节点实例全为新对象」这一契约护栏间接保证（撤销快照恢复的是旧节点实例，替换不得复用旧实例）。
/// </summary>
public sealed class GraphTableConverterTests
{
    private static readonly IReadOnlyCollection<string> ModuleSources = ["Go", "Back"];

    [Fact]
    public void Convert_WithoutFilter_CreatesNoAdapterAndAlgorithmReadsSource()
    {
        GraphConversionResult result = Convert(LegacyFilterSettings.None, Row(1, "峰值"));

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);
        Assert.DoesNotContain(graph.Nodes, n => n.Kind == NodeKind.InputAdapter);

        GraphNode source = SourceOf(graph, "Go");

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal(source.Id, Assert.Single(algorithm.InputIds));
        Assert.Equal(0, result.Statistics.FilterCount);
    }

    [Fact]
    public void Convert_MovingAverageFilter_EmitsAdapterWithTimesAndWindowSize()
    {
        LegacyFilterSettings filter = new() { Type = 1, Times = 2, WindowSize = 5 };

        GraphConversionResult result = Convert(filter, Row(1, "峰值"));
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode source = SourceOf(graph, "Go");
        GraphNode adapter = FilterOf(graph, "Go");
        Assert.Equal("Filter.MovingAverage", adapter.ToolId);
        Assert.Equal($"{source.Name}·滤波", adapter.Name);
        Assert.Equal(2, Assert.IsType<int>(adapter.Parameters["times"]));
        Assert.Equal(5, Assert.IsType<int>(adapter.Parameters["windowSize"]));
        Assert.DoesNotContain("alpha", adapter.Parameters.Keys);

        // 下游必须改接滤波节点：算法上游是滤波节点，滤波节点上游才是数据源
        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal(adapter.Id, Assert.Single(algorithm.InputIds));
        Assert.Equal(source.Id, Assert.Single(adapter.InputIds));

        // 模块声明的每条曲线各一个滤波节点（Go/Back）
        Assert.Equal(ModuleSources.Count, result.Statistics.FilterCount);
    }

    [Theory]
    [InlineData(0.35d, 3, 0.35d)]
    [InlineData(5d, 1, 1d)]     // 越界钳到 1
    [InlineData(-1d, 1, 0d)]    // 越界钳到 0
    public void Convert_LowPassFilter_ClampsAlphaAndKeepsTimes(double alpha, int times, double expected)
    {
        LegacyFilterSettings filter = new() { Type = 2, Alpha = alpha, Times = times };

        GraphConversionResult result = Convert(filter, Row(1, "峰值"));
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode adapter = FilterOf(graph, "Go");
        Assert.Equal("Filter.LowPass", adapter.ToolId);
        Assert.Equal(expected, Assert.IsType<double>(adapter.Parameters["alpha"]));
        Assert.Equal(System.Math.Max(1, times), Assert.IsType<int>(adapter.Parameters["times"]));
        Assert.DoesNotContain("windowSize", adapter.Parameters.Keys);
    }

    [Fact]
    public void Convert_ButterworthFilter_DefaultsSampleRateAndWarns()
    {
        // 老档案没有采样率字段（老程序从硬件配置取），只能按新工具默认 1000 Hz 导入并提示核对
        LegacyFilterSettings filter = new() { Type = 3, Times = 2, CutoffFrequency = 12.5 };

        GraphConversionResult result = Convert(filter, Row(1, "峰值"));
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode adapter = FilterOf(graph, "Go");
        Assert.Equal("Filter.Butterworth", adapter.ToolId);
        Assert.Equal(12.5d, Assert.IsType<double>(adapter.Parameters["cutoffFrequency"]));
        Assert.Equal(1000d, Assert.IsType<double>(adapter.Parameters["sampleRate"]));
        Assert.Equal(2, Assert.IsType<int>(adapter.Parameters["times"]));

        Assert.Contains(
            result.Diagnostics,
            d => d.Code == GraphTableDiagnosticCode.SampleRateDefaulted && d.Severity == GraphTableSeverity.Warning);
    }

    [Fact]
    public void Convert_BothCurves_UseOneFilterPerSource()
    {
        // 老程序对去程/回程各自滤波 => 两个被使用的源必须各有一个滤波节点
        LegacyFilterSettings filter = new() { Type = 1, Times = 1, WindowSize = 3 };

        GraphConversionResult result = Convert(filter, Row(1, "去程项"), Row(3, "回程项"));
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode[] adapters = [.. graph.Nodes.Where(n => n.Kind == NodeKind.InputAdapter)];
        Assert.Equal(2, adapters.Length);
        Assert.Equal(2, result.Statistics.FilterCount);
        Assert.Contains(adapters, a => a.ToolId == "Filter.MovingAverage" && a.Name.EndsWith("·滤波", StringComparison.Ordinal));

        foreach (GraphNode algorithm in graph.Nodes.Where(n => n.Kind == NodeKind.Algorithm))
        {
            string upstreamId = Assert.Single(algorithm.InputIds);
            Assert.Contains(adapters, a => a.Id == upstreamId);
        }
    }

    [Fact]
    public void Convert_FilterToolMissing_ReturnsErrorWithoutGraph()
    {
        // 不允许静默丢滤波：工具缺失即硬错误，否则判定结果会与老程序不一致
        DataProcessingToolRegistry registry = CreateRegistry();
        registry = WithoutFilterTools(registry);
        LegacyFilterSettings filter = new() { Type = 1, Times = 1, WindowSize = 3 };

        GraphConversionResult result = GraphTableConverter.Convert(
            Table(filter, Row(1, "峰值")), ModuleSources, registry);

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.FilterToolMissing);
    }

    [Fact]
    public void Convert_UnsupportedFilterType_ReturnsErrorWithoutGraph()
    {
        LegacyFilterSettings filter = new() { Type = 9 };

        GraphConversionResult result = Convert(filter, Row(1, "峰值"));

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        GraphTableDiagnostic diagnostic = Assert.Single(
            result.Diagnostics,
            d => d.Code == GraphTableDiagnosticCode.FilterToolMissing);
        Assert.Equal("9", diagnostic.Args[0]);
    }

    [Fact]
    public void Convert_SourceNotDeclaredByModule_ReturnsErrorWithoutGraph()
    {
        GraphConversionResult result = GraphTableConverter.Convert(
            Table(LegacyFilterSettings.None, Row(3, "回程项")), ["Go"], CreateRegistry());

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        GraphTableDiagnostic diagnostic = Assert.Single(
            result.Diagnostics,
            d => d.Code == GraphTableDiagnosticCode.SourceNotInModule);
        Assert.Equal("Back", diagnostic.Args[0]);
    }

    [Theory]
    [InlineData(1, "Y", "Max", "[10,80]", JudgeAxis.Y, "[2,8]", "Correct.Point")]
    [InlineData(2, "Y", "Min", "[10,80]", JudgeAxis.Y, "[2,8]", "Correct.Point")]
    [InlineData(5, "Y", "Average", "[10,80]", JudgeAxis.Y, "[2,8]", "Correct.Value")]
    [InlineData(7, "X", "Max", "[2,8]", JudgeAxis.X, "[10,80]", "Correct.Point")]
    [InlineData(8, "X", "Min", "[2,8]", JudgeAxis.X, "[10,80]", "Correct.Point")]
    [InlineData(11, "X", "Average", "[2,8]", JudgeAxis.X, "[10,80]", "Correct.Value")]
    public void Convert_SectionStatisticKinds_MapAxisRangeAndJudge(
        int code,
        string axis,
        string statistic,
        string range,
        JudgeAxis judgeAxis,
        string judgeRange,
        string correctionToolId)
    {
        // 1-12 型：axis=Y 时用角度范围截取、扭矩范围判定；axis=X 时反之
        GraphConversionResult result = Convert(
            LegacyFilterSettings.None,
            Row(code, "统计项", torque: "[2,8]", angle: "[10,80]", k: 1.5, b: 2));
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal("Curve.SectionStatistics", algorithm.ToolId);
        Assert.Equal(axis, algorithm.Parameters["axis"]);
        Assert.Equal(statistic, algorithm.Parameters["statistic"]);
        Assert.Equal(range, algorithm.Parameters["range"]);

        GraphNode correction = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Correction);
        Assert.Equal(correctionToolId, correction.ToolId);

        GraphNode output = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output);
        Assert.Equal(judgeAxis, output.JudgeAxis);
        Assert.Equal(judgeRange, output.JudgeRange);
        Assert.Equal(OutputAxis.XAndY, output.OutputAxis);
        Assert.Equal(correction.Id, Assert.Single(output.InputIds));
    }

    [Fact]
    public void Convert_XByY_UsesTorqueLowAsTargetOnXAxis()
    {
        // 14/15 型：以扭矩范围下限为目标值在整条曲线找 Y 最近点，输出该点 X（查询轴 Y，不写 range）
        GraphConversionResult result = Convert(
            LegacyFilterSettings.None,
            Row(14, "由Y查X", torque: "[2,8]", angle: "[10,80]", k: 1.5, b: 2));
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal("Curve.Interpolate", algorithm.ToolId);
        Assert.Equal("Y", algorithm.Parameters["queryAxis"]);
        Assert.Equal(2d, Assert.IsType<double>(algorithm.Parameters["targetValue"]));
        Assert.DoesNotContain("range", algorithm.Parameters.Keys);

        // 输出 X => 走 X 轴补偿与角度范围判定
        GraphNode correction = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Correction);
        Assert.Equal("Correct.Point", correction.ToolId);
        Assert.Equal("Linear", correction.Parameters["xMode"]);
        Assert.Equal("None", correction.Parameters["yMode"]);
        Assert.Equal(1.5d, Assert.IsType<double>(correction.Parameters["xK"]));
        Assert.Equal(2d, Assert.IsType<double>(correction.Parameters["xB"]));

        GraphNode output = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output);
        Assert.Equal(JudgeAxis.X, output.JudgeAxis);
        Assert.Equal("[10,80]", output.JudgeRange);
    }

    [Fact]
    public void Convert_YByX_UsesAngleLowAsTargetOnYAxis()
    {
        GraphConversionResult result = Convert(
            LegacyFilterSettings.None,
            Row(16, "由X查Y", torque: "[2,8]", angle: "[10,80]", k: 1.5, b: 2));
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal("Curve.Interpolate", algorithm.ToolId);
        Assert.Equal("X", algorithm.Parameters["queryAxis"]);
        Assert.Equal(10d, Assert.IsType<double>(algorithm.Parameters["targetValue"]));

        GraphNode correction = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Correction);
        Assert.Equal("Linear", correction.Parameters["yMode"]);
        Assert.Equal("None", correction.Parameters["xMode"]);
        Assert.Equal(1.5d, Assert.IsType<double>(correction.Parameters["yK"]));
        Assert.Equal(2d, Assert.IsType<double>(correction.Parameters["yB"]));

        GraphNode output = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output);
        Assert.Equal(JudgeAxis.Y, output.JudgeAxis);
        Assert.Equal("[2,8]", output.JudgeRange);
    }

    [Fact]
    public void Convert_InflectionKinds_MapConcavityAndDescending()
    {
        // 20/21 与 24/25（现场口径）是常规拐点；28/29 是开发版下降沿拐点残留；
        // X/Y 区间都是可选限定
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(LegacyFilterSettings.None, Row(28, "下降凹拐点", torque: "[2,8]", angle: "[10,80]")).Graph);
        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal("Curve.InflectionPoint", algorithm.ToolId);
        Assert.Equal("Concave", algorithm.Parameters["concavity"]);
        Assert.Equal(true, Assert.IsType<bool>(algorithm.Parameters["descending"]));
        Assert.Equal("[10,80]", algorithm.Parameters["range"]);
        Assert.Equal("[2,8]", algorithm.Parameters["yRange"]);

        graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(LegacyFilterSettings.None, Row(21, "凸拐点")).Graph);
        algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal("Convex", algorithm.Parameters["concavity"]);
        Assert.Equal(false, Assert.IsType<bool>(algorithm.Parameters["descending"]));
    }

    [Theory]
    [InlineData(22, "Valley")]
    [InlineData(23, "Peak")]
    [InlineData(26, "Valley")]
    [InlineData(27, "Peak")]
    [InlineData(30, "Valley")]
    [InlineData(31, "Peak")]
    public void Convert_ExtremaKinds_MapTypeAndOptionalRanges(int code, string type)
    {
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(LegacyFilterSettings.None, Row(code, "极值", torque: "[2,8]", angle: "[10,80]")).Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal("Curve.LocalExtrema", algorithm.ToolId);
        Assert.Equal(type, algorithm.Parameters["type"]);
        Assert.Equal("[10,80]", algorithm.Parameters["range"]);
        Assert.Equal("[2,8]", algorithm.Parameters["yRange"]);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(22)]
    [InlineData(24)]
    [InlineData(26)]
    [InlineData(28)]
    [InlineData(30)]
    [InlineData(31)]
    public void Convert_InflectionAndExtrema_DoNotCompensateJudgeOrGrade(int code)
    {
        // 拐点/极值只给点，不补偿、不按范围判定、不分级：老程序 flag 恒 true、level 空
        GraphTableTestItemRow row = Row(
            code, "拐点极值", k: 2, b: 5,
            levels: [new LevelRule { LevelName = "A", JudgeRange = "[0,1]" }]);

        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(LegacyFilterSettings.None, row).Graph);

        Assert.DoesNotContain(graph.Nodes, n => n.Kind == NodeKind.Correction);
        GraphNode output = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output);
        Assert.Null(output.JudgeRange);
        Assert.Empty(output.Levels);
        // 算法产出即通过（对标老程序 flag=true）：不能当「未判定」导出 N/A
        Assert.Equal(OutputJudgeMode.AlgorithmOk, output.JudgeMode);
    }

    [Fact]
    public void Convert_NeutralCompensation_SkipsCorrectionNode()
    {
        // K=1 且 B=0 时补偿节点是纯噪声（旧实现同样不产生结果变化）
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(LegacyFilterSettings.None, Row(1, "峰值", k: 1d, b: 0d)).Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        GraphNode output = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output);
        Assert.DoesNotContain(graph.Nodes, n => n.Kind == NodeKind.Correction);
        Assert.Equal(algorithm.Id, Assert.Single(output.InputIds));
    }

    [Fact]
    public void Convert_Calculation_BakesCompensationAndNamesVariablesInOrder()
    {
        // 旧程序变量名按出现顺序 A/B/C；被引用行先按自身补偿轴套 (v*K+B) 再参与公式
        GraphTableTestItemRow first = Row(1, "测试一", torque: "[2,8]", angle: "[10,80]", k: 1.5, b: 2);
        GraphTableTestItemRow second = Row(7, "测试二", torque: "[1,9]", angle: "[5,45]");
        GraphTableCalculationRow calc = Calculation("计算一", k: 2, b: 1, judgeRange: "[0,100]");
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = first.SourceId, Axis = 2 });
        calc.Tokens.Add(new LegacyExpressionToken { Text = "+" });
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = second.SourceId, Axis = 1 });

        GraphTableDocument table = Table(LegacyFilterSettings.None, first, second);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode math = Assert.Single(graph.Nodes, n => n.ToolId == "Math.Expression");
        Assert.Equal("(A*1.5+2)+B", math.Parameters["expression"]);

        Dictionary<string, string> variables = Assert.IsType<Dictionary<string, string>>(math.Parameters["variables"]);
        Assert.Equal(new[] { "A", "B" }, variables.Keys);
        Assert.Equal("测试一", variables["A"]);
        Assert.Equal("测试二", variables["B"]);
        Assert.Equal(2, math.InputIds.Count);

        Dictionary<string, string> axes = Assert.IsType<Dictionary<string, string>>(math.Parameters["variableAxes"]);
        Assert.Equal("Y", axes["A"]);
        Assert.Equal("X", axes["B"]);

        GraphNode correction = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Correction && n.ToolId == "Correct.Value");
        Assert.Equal("Linear", correction.Parameters["mode"]);
        Assert.Equal(2d, Assert.IsType<double>(correction.Parameters["k"]));
        Assert.Equal(1d, Assert.IsType<double>(correction.Parameters["b"]));

        // 名称按节点种类查重：计算项节点占用「计算一」不再影响同名的输出项（只有同一种类之间才查重）；
        // 两个测试项也各有输出，这里按「上游是计算项校正节点」定位
        GraphNode output = Assert.Single(
            graph.Nodes, n => n.Kind == NodeKind.Output && n.InputIds.Contains(correction.Id));
        Assert.Equal("计算一", output.Name);
        Assert.Equal(JudgeAxis.Y, output.JudgeAxis);
        Assert.Equal("[0,100]", output.JudgeRange);
        Assert.Equal(correction.Id, Assert.Single(output.InputIds));
    }

    [Fact]
    public void Convert_Calculation_VariableAxisNoneDegradesToYWithWarning()
    {
        GraphTableTestItemRow row = Row(1, "测试一");
        GraphTableCalculationRow calc = Calculation("计算一");
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = row.SourceId, Axis = 0 });

        GraphTableDocument table = Table(LegacyFilterSettings.None, row);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        Dictionary<string, string> axes = Assert.IsType<Dictionary<string, string>>(
            Assert.Single(graph.Nodes, n => n.ToolId == "Math.Expression").Parameters["variableAxes"]);
        Assert.Equal("Y", axes["A"]);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.VariableAxisUnsupported);
    }

    [Fact]
    public void Convert_Calculation_UnknownReferenceReturnsErrorWithoutGraph()
    {
        GraphTableCalculationRow calc = Calculation("计算一");
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = Guid.NewGuid(), Axis = 2 });

        GraphTableDocument table = Table(LegacyFilterSettings.None, Row(1, "测试一"));
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        GraphTableDiagnostic diagnostic = Assert.Single(
            result.Diagnostics,
            d => d.Code == GraphTableDiagnosticCode.CalculationReferenceUnsupported);
        Assert.Equal("计算一", diagnostic.Args[0]);
    }

    [Fact]
    public void Convert_Calculation_WithoutVariableReturnsExpressionEmpty()
    {
        GraphTableCalculationRow calc = Calculation("计算一");
        calc.Tokens.Add(new LegacyExpressionToken { Text = "1+2" });

        GraphTableDocument table = Table(LegacyFilterSettings.None, Row(1, "测试一"));
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.ExpressionEmpty && d.Args[0] == "计算一");
    }

    [Fact]
    public void Convert_IntervalCalculationType_UsesSectionStatisticsEnhanced()
    {
        // 老 1-12 型 = 区间增强：参考行走被引用行的原始算法节点（不经校正），曲线走 Source/Filter；
        // 参数 axis/statistic 由类型码派生，range 取选取范围；手动无滤波时只建 Source 不建 Filter
        GraphTableTestItemRow reference = Row(1, "参考行", torque: "[2,8]", angle: "[10,80]");
        GraphTableCalculationRow calc = Calculation("区间计算");
        calc.CalculateTypeCode = 1; // Interval：axis=Y，statistic=Max，curve=Go
        calc.SelectRange = "[10,50]";
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = reference.SourceId, Axis = 2 });

        GraphTableDocument table = Table(LegacyFilterSettings.None, reference);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.ToolId == "Curve.SectionStatisticsEnhanced");
        Assert.Equal("Y", algorithm.Parameters["axis"]);
        Assert.Equal("Max", algorithm.Parameters["statistic"]);
        Assert.Equal("[10,50]", algorithm.Parameters["range"]);

        // InputIds = [参考行算法节点（原始点）, 曲线源]，顺序锁定
        GraphNode referenceAlgorithm = Assert.Single(graph.Nodes, n => n.ToolId == "Curve.SectionStatistics");
        GraphNode source = SourceOf(graph, "Go");
        Assert.Equal(new[] { referenceAlgorithm.Id, source.Id }, algorithm.InputIds);
        Assert.DoesNotContain(graph.Nodes, n => n.Kind == NodeKind.InputAdapter);

        // 输出判定轴按统计轴 Y 派生
        GraphNode output = Assert.Single(
            graph.Nodes, n => n.Kind == NodeKind.Output && n.InputIds.Contains(algorithm.Id));
        Assert.Equal(JudgeAxis.Y, output.JudgeAxis);
    }

    [Theory]
    [InlineData("[10,20]")]
    [InlineData("10")] // 裸数字同样取下限作目标值
    public void Convert_LookupCalculationType_UsesCoordinateEnhanced(string selectRange)
    {
        // 老 14-17 型 = 查找值增强：targetValue 取选取范围首段下限，不写 range；查询轴 Y 时判 X 轴
        GraphTableTestItemRow reference = Row(1, "参考行");
        GraphTableCalculationRow calc = Calculation("查找计算");
        calc.CalculateTypeCode = 14; // Lookup：查询轴 Y（由Y查X），curve=Go
        calc.SelectRange = selectRange;
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = reference.SourceId, Axis = 2 });

        GraphTableDocument table = Table(LegacyFilterSettings.None, reference);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.ToolId == "Curve.CoordinateEnhanced");
        Assert.Equal("Y", algorithm.Parameters["queryAxis"]);
        Assert.Equal(10d, Assert.IsType<double>(algorithm.Parameters["targetValue"]));
        Assert.DoesNotContain("range", algorithm.Parameters.Keys);

        GraphNode output = Assert.Single(
            graph.Nodes, n => n.Kind == NodeKind.Output && n.InputIds.Contains(algorithm.Id));
        Assert.Equal(JudgeAxis.X, output.JudgeAxis);
    }

    [Fact]
    public void Convert_IntervalCalculation_AverageReferenceRow_ReturnsReferenceRowUnsupported()
    {
        // 平均值类型输出数值而非定位点，无法作坐标偏移参考点（老程序同样禁止）——Error 阻断落图
        GraphTableTestItemRow reference = Row(5, "均值参考");
        GraphTableCalculationRow calc = Calculation("区间计算");
        calc.CalculateTypeCode = 1;
        calc.SelectRange = "[10,50]";
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = reference.SourceId, Axis = 2 });

        GraphTableDocument table = Table(LegacyFilterSettings.None, reference);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        GraphTableDiagnostic diagnostic = Assert.Single(
            result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.ReferenceRowUnsupported);
        Assert.Equal("区间计算", diagnostic.Args[0]);
    }

    [Fact]
    public void Convert_IntervalCalculation_MissingSelectRange_ReturnsRangeEmpty()
    {
        // 增强节点以参考点为原点做相对偏移统计，缺区间无法定位——按 RangeEmpty 报错
        GraphTableTestItemRow reference = Row(1, "参考行");
        GraphTableCalculationRow calc = Calculation("区间计算");
        calc.CalculateTypeCode = 1;
        calc.SelectRange = string.Empty;
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = reference.SourceId, Axis = 2 });

        GraphTableDocument table = Table(LegacyFilterSettings.None, reference);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.RangeEmpty && d.Args[0] == "区间计算");
    }

    [Fact]
    public void Convert_IntervalCalculation_ReferenceToUnknownRow_ReturnsCalculationChainUnsupported()
    {
        // 增强类型首个变量指向计算项/已舍弃行（不在 _testNodes）：计算项链不支持，Error 阻断
        GraphTableCalculationRow calc = Calculation("区间计算");
        calc.CalculateTypeCode = 1;
        calc.SelectRange = "[10,50]";
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = Guid.NewGuid(), Axis = 2 });

        GraphTableDocument table = Table(LegacyFilterSettings.None, Row(1, "参考行"));
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        GraphTableDiagnostic diagnostic = Assert.Single(
            result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.CalculationChainUnsupported);
        Assert.Equal("区间计算", diagnostic.Args[0]);
    }

    [Fact]
    public void Convert_IntervalCalculation_NoReferencePoint_FallsBackToSectionStatistics()
    {
        // 非自定义区间类型但没有选点（无表达式）：老档案兼容→降级为绝对区间统计 Curve.SectionStatistics（单曲线输入）
        GraphTableCalculationRow calc = Calculation("区间计算");
        calc.CalculateTypeCode = 1; // Interval：axis=Y，statistic=Max，curve=Go
        calc.SelectRange = "[10,50]";
        // 无 Tokens：没有参考点

        GraphTableDocument table = Table(LegacyFilterSettings.None);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal("Curve.SectionStatistics", algorithm.ToolId);
        Assert.Equal("Y", algorithm.Parameters["axis"]);
        Assert.Equal("Max", algorithm.Parameters["statistic"]);
        Assert.Equal("[10,50]", algorithm.Parameters["range"]);

        // 非增强：单曲线输入（无参考点），指向 Go 源；不生成增强节点
        GraphNode source = SourceOf(graph, "Go");
        Assert.Equal(new[] { source.Id }, algorithm.InputIds);
        Assert.DoesNotContain(graph.Nodes, n => n.ToolId == "Curve.SectionStatisticsEnhanced");

        GraphNode output = Assert.Single(
            graph.Nodes, n => n.Kind == NodeKind.Output && n.InputIds.Contains(algorithm.Id));
        Assert.Equal(JudgeAxis.Y, output.JudgeAxis);
    }

    [Fact]
    public void Convert_LookupCalculation_NoReferencePoint_FallsBackToInterpolate()
    {
        // 非自定义查找类型但没有选点：降级为 Curve.Interpolate（查询轴 Y，targetValue 取首段下限）
        GraphTableCalculationRow calc = Calculation("查找计算");
        calc.CalculateTypeCode = 14; // Lookup：查询轴 Y（由Y查X），curve=Go
        calc.SelectRange = "[20,30]";

        GraphTableDocument table = Table(LegacyFilterSettings.None);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);
        Assert.Equal("Curve.Interpolate", algorithm.ToolId);
        Assert.Equal("Y", algorithm.Parameters["queryAxis"]);
        Assert.Equal(20d, Assert.IsType<double>(algorithm.Parameters["targetValue"]));
        Assert.DoesNotContain("range", algorithm.Parameters.Keys);
        Assert.DoesNotContain(graph.Nodes, n => n.ToolId == "Curve.CoordinateEnhanced");

        GraphNode source = SourceOf(graph, "Go");
        Assert.Equal(new[] { source.Id }, algorithm.InputIds);

        GraphNode output = Assert.Single(
            graph.Nodes, n => n.Kind == NodeKind.Output && n.InputIds.Contains(algorithm.Id));
        Assert.Equal(JudgeAxis.X, output.JudgeAxis);
    }

    [Fact]
    public void Convert_IntervalCalculation_RangeEmptyWithoutReference_ReturnsRangeEmpty()
    {
        // 无参考点且选取区间也为空：非增强节点无法定位绝对区间——按 RangeEmpty 报错，不落图
        GraphTableCalculationRow calc = Calculation("区间计算");
        calc.CalculateTypeCode = 1;
        calc.SelectRange = string.Empty;
        // 无 Tokens

        GraphTableDocument table = Table(LegacyFilterSettings.None);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.RangeEmpty && d.Args[0] == "区间计算");
    }

    [Fact]
    public void Convert_IntervalCalculation_ReferenceTokenAxisX_LegacyInputDefect_StillUsesEnhanced()
    {
        // 老档案里区间计算项的参考点 token 违规记成 X（应属 XY 点类型）：转换器只看 TestId、不看轴，仍走增强节点
        GraphTableTestItemRow reference = Row(1, "参考行");
        GraphTableCalculationRow calc = Calculation("区间计算");
        calc.CalculateTypeCode = 1;
        calc.SelectRange = "[10,50]";
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = reference.SourceId, Axis = 1 }); // X=1（违规）

        GraphTableDocument table = Table(LegacyFilterSettings.None, reference);
        table.Calculations.Add(calc);

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.ToolId == "Curve.SectionStatisticsEnhanced");
        GraphNode referenceAlgorithm = Assert.Single(graph.Nodes, n => n.ToolId == "Curve.SectionStatistics");
        GraphNode source = SourceOf(graph, "Go");
        // 增强节点：InputIds = [参考点, 曲线]，说明没被误降级为非增强
        Assert.Equal(new[] { referenceAlgorithm.Id, source.Id }, algorithm.InputIds);
    }

    [Fact]
    public void LegacyExpressionTokenParser_RebuildsTokensAndRoundTrips()
    {
        // 编辑器回写文本 → Tokens 的护栏：命中变量表的标识符才成变量 token，
        // 函数名/括号/数字/运算符均归符号 token（不误判为变量），文本可原样拼回
        Guid first = Guid.NewGuid();
        Guid second = Guid.NewGuid();
        Dictionary<string, (Guid TestId, int Axis)> nameMap = new(StringComparer.Ordinal)
        {
            ["A"] = (first, 2),
            ["B"] = (second, 1)
        };

        List<LegacyExpressionToken> tokens = LegacyExpressionTokenParser.Parse("A+sqrt(B)*2", nameMap);

        Assert.Equal(4, tokens.Count);
        Assert.True(tokens[0].IsVariable);
        Assert.Equal(first, tokens[0].TestId);
        Assert.Equal(2, tokens[0].Axis);
        Assert.Equal("A", tokens[0].VariableName);
        Assert.False(tokens[1].IsVariable);
        Assert.Equal("+sqrt(", tokens[1].Text);
        Assert.True(tokens[2].IsVariable);
        Assert.Equal(second, tokens[2].TestId);
        Assert.Equal("B", tokens[2].VariableName);
        Assert.Equal(")*2", tokens[3].Text);

        // 文本往返一致（变量用 VariableName 回拼）
        Assert.Equal("A+sqrt(B)*2", LegacyExpressionTokenParser.ComposeExpression(tokens, token => token.VariableName));
    }

    [Fact]
    public void Convert_RowWithoutRequiredRange_ReturnsRangeEmptyError()
    {
        // 1-4 型必需角度范围：缺了在新工具里算不出结果，必须报错让用户回表格补全
        GraphConversionResult result = Convert(LegacyFilterSettings.None, Row(1, "缺区间", angle: ""));

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.RangeEmpty && d.Args[0] == "缺区间");
    }

    [Fact]
    public void Convert_EmptyJudgeRange_KeepsLegacyAlwaysNgSemantics()
    {
        // 旧程序空判定范围 = 恒 NG（IsValueInRange 对空串返回 false）；
        // 不能降级成「不判定」，否则老程序判 NG 的项在新程序里会变成 N/A
        GraphConversionResult result = Convert(LegacyFilterSettings.None, Row(1, "空判定", torque: ""));

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);
        GraphNode output = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output);
        Assert.Null(output.JudgeRange);
        Assert.Equal(OutputJudgeMode.RangeRequired, output.JudgeMode);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.JudgeRangeEmpty && d.Severity == GraphTableSeverity.Warning);
    }

    [Fact]
    public void Convert_UnsupportedTableRow_IsSkippedWithWarning()
    {
        // 表格里残留「未选择测试类型」的行（用户新增行默认 0）：跳过并诊断，不阻断其他行
        GraphConversionResult result = Convert(LegacyFilterSettings.None, Row(0, "未选择"), Row(1, "正常"));

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);
        Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.UnsupportedTestType && d.Severity == GraphTableSeverity.Warning);
    }

    [Fact]
    public void Convert_DuplicateOutputNames_StayUniqueAndWarn()
    {
        GraphConversionResult result = Convert(LegacyFilterSettings.None, Row(1, "同名"), Row(5, "同名"));

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);
        GraphNode[] outputs = [.. graph.Nodes.Where(n => n.Kind == NodeKind.Output)];
        Assert.Equal(2, outputs.Select(o => o.Name).Distinct(StringComparer.Ordinal).Count());
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.DuplicateName);
    }

    [Fact]
    public void Convert_SameNameAcrossNodeKinds_KeepsBothOriginalNames()
    {
        // 一个老测试项拆成「计算项 + 输出项」两步：两步分属不同节点种类，同名不算冲突，
        // 若沿用全局一张占用表，输出项会被无谓地改成「同名2」
        GraphConversionResult result = Convert(LegacyFilterSettings.None, Row(1, "同名"));

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);
        Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm && n.Name == "同名");
        Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output && n.Name == "同名");
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.DuplicateName);
    }

    [Fact]
    public void Convert_NoRows_ReturnsNothingToGenerateError()
    {
        GraphConversionResult result = GraphTableConverter.Convert(
            new GraphTableDocument(), ModuleSources, CreateRegistry());

        Assert.True(result.HasErrors);
        Assert.Null(result.Graph);
        Assert.Contains(result.Diagnostics, d => d.Code == GraphTableDiagnosticCode.NothingToGenerate);
    }

    [Fact]
    public void Convert_OverallLevelSource_MapsToEnabledOutputOnly()
    {
        GraphTableTestItemRow enabled = Row(1, "总等级来源");
        GraphTableDocument table = Table(LegacyFilterSettings.None, enabled);
        table.OverallLevelSourceTestId = enabled.SourceId;

        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            GraphTableConverter.Convert(table, ModuleSources, CreateRegistry()).Graph);
        GraphNode output = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output);
        Assert.Equal(output.Id, graph.OverallLevelSourceId);

        // 目标行被禁用时留空（禁用的输出项不参与总等级）
        GraphTableTestItemRow disabled = Row(1, "禁用来源", enabled: false);
        GraphTableDocument disabledTable = Table(LegacyFilterSettings.None, disabled);
        disabledTable.OverallLevelSourceTestId = disabled.SourceId;
        GraphConversionResult disabledResult = GraphTableConverter.Convert(disabledTable, ModuleSources, CreateRegistry());
        Assert.Null(Assert.IsType<ProcessingGraphDefinition>(disabledResult.Graph).OverallLevelSourceId);
    }

    [Fact]
    public void Convert_DisabledRow_CarriesEnabledToAlgorithmAndOutput()
    {
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(LegacyFilterSettings.None, Row(1, "禁用行", enabled: false)).Graph);

        Assert.False(Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm).Enabled);
        Assert.False(Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Output).Enabled);
    }

    [Fact]
    public void Convert_Layout_LayersByLongestPath()
    {
        LegacyFilterSettings filter = new() { Type = 1, Times = 1, WindowSize = 3 };
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(filter, Row(1, "峰值")).Graph);

        GraphNode source = SourceOf(graph, "Go");
        GraphNode adapter = FilterOf(graph, "Go");
        GraphNode algorithm = Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Algorithm);

        Assert.True(source.EditorX < adapter.EditorX);
        Assert.True(adapter.EditorX < algorithm.EditorX);
    }

    [Fact]
    public void Convert_ParameterKeys_MatchToolCatalog()
    {
        // 主工程 ToolParameterCatalog 不在本测试工程引用范围内，只能硬编码键名：
        // 这些键是工具读取参数的唯一契约，改名会让导入的滤波/统计/表达式参数静默失效
        HashSet<string> filterKeys = ["times", "windowSize", "alpha", "cutoffFrequency", "sampleRate"];
        HashSet<string> statisticKeys = ["axis", "statistic", "range", "queryAxis", "targetValue", "concavity", "descending", "yRange", "type"];
        HashSet<string> expressionKeys = ["expression", "variables", "variableAxes"];
        HashSet<string> correctionKeys = ["mode", "k", "b", "xMode", "xK", "xB", "yMode", "yK", "yB"];
        HashSet<string> curveDisplayKeys = ["curveColor", "showOnChart"];
        HashSet<string> curveSinkKeys = ["exportXlsx"];
        HashSet<string> dataSinkKeys = ["saveScreenshot"];

        GraphTableDocument table = BuildRichTable();
        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, CreateRegistry());
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        foreach (GraphNode node in graph.Nodes)
        {
            HashSet<string> allowed = node.ToolId switch
            {
                "Filter.MovingAverage" or "Filter.LowPass" or "Filter.Butterworth" => filterKeys,
                "Curve.SectionStatistics" or "Curve.Interpolate" or "Curve.InflectionPoint" or "Curve.LocalExtrema" => statisticKeys,
                "Math.Expression" => expressionKeys,
                "Correct.Point" or "Correct.Value" => correctionKeys,
                "Output.CurveDisplay" => curveDisplayKeys,
                "Persist.CurveSink" => curveSinkKeys,
                "Persist.DataSink" => dataSinkKeys,
                _ => []
            };

            Assert.All(node.Parameters.Keys, key => Assert.Contains(key, allowed));
        }

        // 表达式三键必须齐（缺 variables 时变量名无从解析）
        GraphNode math = Assert.Single(graph.Nodes, n => n.ToolId == "Math.Expression");
        Assert.Equal(new[] { "expression", "variables", "variableAxes" }, math.Parameters.Keys);

        // 三种滤波的键集合逐一锁定
        GraphNode movingAverage = FilterOf(
            Assert.IsType<ProcessingGraphDefinition>(Convert(new LegacyFilterSettings { Type = 1 }, Row(1, "峰值")).Graph), "Go");
        Assert.Equal(new[] { "times", "windowSize" }, movingAverage.Parameters.Keys);

        GraphNode lowPass = FilterOf(
            Assert.IsType<ProcessingGraphDefinition>(Convert(new LegacyFilterSettings { Type = 2 }, Row(1, "峰值")).Graph), "Go");
        Assert.Equal(new[] { "times", "alpha" }, lowPass.Parameters.Keys);

        GraphNode butterworth = FilterOf(
            Assert.IsType<ProcessingGraphDefinition>(Convert(new LegacyFilterSettings { Type = 3 }, Row(1, "峰值")).Graph), "Go");
        Assert.Equal(new[] { "times", "cutoffFrequency", "sampleRate" }, butterworth.Parameters.Keys);
    }

    [Fact]
    public void Convert_RichTable_ProducesGraphAcceptedByValidator()
    {
        // 真实工具注册表 + 生成结果必须零错误：这是「一键生成」承诺的唯一硬证据
        GraphTableDocument table = BuildRichTable();
        IDataProcessingToolRegistry registry = CreateRegistry();

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, registry);

        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);
        IReadOnlyList<GraphValidationError> errors = GraphValidator.ValidateDetailed(
            graph, toolId => string.IsNullOrWhiteSpace(toolId) ? null : registry.Get(toolId));
        Assert.Empty(errors);

        // 替换契约（ReplaceGraph 的输入）：节点 Id 唯一、实例互不相同（旧图实例不可被复用）
        Assert.Equal(graph.Nodes.Count, graph.Nodes.Select(n => n.Id).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(graph.Nodes.Count, graph.Nodes.Distinct(ReferenceEqualityComparer.Instance).Count());
        Assert.Equal(OverallJudgeLogic.And, graph.OverallJudgeLogic);
    }

    [Fact]
    public void Convert_BuildsCurveDisplayAndPersistenceChainForEveryModuleCurve()
    {
        // 生成的档案默认要覆盖模块声明的全部输入曲线：每条曲线 = 源（→滤波）→ 曲线输出 → 曲线持久化。
        // 只建表格用到的那条曲线时，另一条曲线在现场无从显示/落盘（只能手工补节点）
        LegacyFilterSettings filter = new() { Type = 1, Times = 1, WindowSize = 3 };
        GraphTableDocument table = Table(filter, Row(1, "去程项"), Row(3, "回程项"));
        IDataProcessingToolRegistry registry = CreateRegistry();

        GraphConversionResult result = GraphTableConverter.Convert(table, ModuleSources, registry);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        foreach (string key in ModuleSources)
        {
            GraphNode source = SourceOf(graph, key);
            GraphNode adapter = FilterOf(graph, key);

            GraphNode display = Assert.Single(
                graph.Nodes, n => n.Kind == NodeKind.PostOutput && n.InputIds.Contains(adapter.Id));
            Assert.Equal("Output.CurveDisplay", display.ToolId);
            Assert.Equal($"{source.Name}·曲线输出", display.Name);
            Assert.True(Assert.IsType<bool>(display.Parameters["showOnChart"]));

            GraphNode curveSink = Assert.Single(
                graph.Nodes, n => n.Kind == NodeKind.Persistence && n.InputIds.Contains(display.Id));
            Assert.Equal("Persist.CurveSink", curveSink.ToolId);
            Assert.Equal($"{source.Name}·曲线持久化", curveSink.Name);
            Assert.True(Assert.IsType<bool>(curveSink.Parameters["exportXlsx"]));
        }

        // 曲线输出/曲线持久化 各两条（Go/Back），再加一个结果数据持久化
        Assert.Equal(ModuleSources.Count, result.Statistics.CurveOutputCount);
        Assert.Equal(ModuleSources.Count + 1, result.Statistics.PersistenceCount);

        // 新增节点不能破坏「一键生成即可执行」：真实注册表校验零错误
        Assert.Empty(GraphValidator.ValidateDetailed(
            graph, toolId => string.IsNullOrWhiteSpace(toolId) ? null : registry.Get(toolId)));
    }

    [Fact]
    public void Convert_CurveSources_NameCurveOutputsByCurveNameAndColorThemDifferently()
    {
        // 曲线输出节点名就是图表图例名：必须用曲线原始输入名（去程/回程/全程），不能是「Go·曲线输出」；
        // 颜色则各取一只，否则多条曲线在图上颜色一样、根本分不出哪条是哪条
        LegacyCurveSource[] sources =
        [
            new("Go", "去程", "#F5222D"),
            new("Back", "回程", "#1677FF"),
            new("Total", "全程", "#52C41A")
        ];

        GraphConversionResult result = GraphTableConverter.Convert(
            Table(LegacyFilterSettings.None, Row(1, "峰值")), sources, CreateRegistry());
        Assert.False(result.HasErrors);
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(result.Graph);

        foreach (LegacyCurveSource source in sources)
        {
            GraphNode display = Assert.Single(
                graph.Nodes, n => n.Kind == NodeKind.PostOutput && n.Name == source.DisplayName);
            Assert.Equal(source.ColorHex, Assert.IsType<string>(display.Parameters["curveColor"]));
        }

        string[] colors = [.. graph.Nodes
            .Where(n => n.Kind == NodeKind.PostOutput)
            .Select(n => Assert.IsType<string>(n.Parameters["curveColor"]))];
        Assert.Equal(colors.Length, colors.Distinct(StringComparer.OrdinalIgnoreCase).Count());

        // 名称改了不得影响可执行性
        Assert.Empty(GraphValidator.ValidateDetailed(
            graph, toolId => string.IsNullOrWhiteSpace(toolId) ? null : CreateRegistry().Get(toolId)));
    }

    [Fact]
    public void Convert_DuplicateCurveName_AddsSuffix()
    {
        // 节点名在整张图里必须唯一：曲线名重复时按旧规则加序号
        LegacyCurveSource[] sources = [new("Go", "去程", "#F5222D"), new("Back", "去程", "#1677FF")];

        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            GraphTableConverter.Convert(Table(LegacyFilterSettings.None, Row(1, "峰值")), sources, CreateRegistry()).Graph);

        string[] displayNames = [.. graph.Nodes
            .Where(n => n.Kind == NodeKind.PostOutput)
            .Select(n => n.Name)];
        Assert.Equal(["去程", "去程2"], displayNames);
    }

    [Fact]
    public void Convert_DataSink_CollectsEveryEnabledOutput()
    {
        // 数据持久化节点接住全部测试项输出：引擎按「直接上游」标记 ShouldPersist，
        // 少接一条现场就会少保存一项结果
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(LegacyFilterSettings.None, Row(1, "测试一"), Row(3, "测试二")).Graph);

        GraphNode dataSink = Assert.Single(graph.Nodes, n => n.ToolId == "Persist.DataSink");
        Assert.Equal(NodeKind.Persistence, dataSink.Kind);
        Assert.Equal("数据持久化", dataSink.Name);
        // 生成的档案默认不开工位截图（截图体积大，日产量高时缩短存储期限；与 ToolParameterCatalog 默认一致）
        Assert.False(Assert.IsType<bool>(dataSink.Parameters["saveScreenshot"]));

        string[] outputIds = [.. graph.Nodes.Where(n => n.Kind == NodeKind.Output).Select(n => n.Id)];
        Assert.Equal(2, outputIds.Length);
        Assert.Equal(outputIds, dataSink.InputIds);
    }

    [Fact]
    public void Convert_AllRowsDisabled_OmitsDataSink()
    {
        // 输出全禁用时数据持久化节点会零有效上游（校验器按有效图判定）→ 不建节点，图仍可执行
        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            Convert(LegacyFilterSettings.None, Row(1, "禁用行", enabled: false)).Graph);

        Assert.DoesNotContain(graph.Nodes, n => n.ToolId == "Persist.DataSink");

        // 曲线链不依赖测试项，仍按模块声明的曲线全量保留
        Assert.Equal(ModuleSources.Count, graph.Nodes.Count(n => n.Kind == NodeKind.PostOutput));
    }

    [Theory]
    [InlineData(false)] // 无档案级滤波：曲线输出直接挂数据源
    [InlineData(true)]  // 有档案级滤波：断头要穿过滤波节点继续传播
    public void Convert_DisabledCurveSource_DoesNotBlockOtherIndependentCurves(bool withFilter)
    {
        // 回归（现场反馈）：禁用某条曲线的数据源（如总曲线）后，其他完全独立的曲线链路必须照常计算。
        // 早先「曲线输出/曲线持久化」这类节点会因有效入边被禁用上游清零，被诊断成「至少需要一个上游」的
        // 阻塞错误 → 整图判非法 → 引擎给每个启用输出项产失败项，连带 Go/Back 也完全不计算。
        // 正确语义：禁用一条链的源头只让这条链整体退出（递归到下游），其他链路照常。
        IReadOnlyCollection<string> sources = ["Go", "Back", "Total"];
        LegacyFilterSettings filter = withFilter
            ? new LegacyFilterSettings { Type = 1, Times = 1, WindowSize = 3 }
            : LegacyFilterSettings.None;
        GraphTableDocument table = new() { ArchiveName = "三曲线档案", Filter = filter };
        table.TestItems.Add(Row(1, "扭矩峰值"));

        ProcessingGraphDefinition graph = Assert.IsType<ProcessingGraphDefinition>(
            GraphTableConverter.Convert(table, sources, CreateRegistry()).Graph);

        SourceOf(graph, "Total").Enabled = false;

        // ① 整图仍合法：断流属非阻塞提示，不是配置错误
        Assert.Empty(GraphValidator.ValidateDetailed(graph, toolId => CreateRegistry().Get(toolId)));

        // ② 独立链路照常执行：只给 Go 曲线数据，Go 链上的测试项必须仍然算出结果
        GraphExecutionResult execution = new ProcessingGraphEngine(CreateRegistry()).Execute(
            graph,
            new Dictionary<string, CurveData>(StringComparer.Ordinal)
            {
                ["Go"] = new CurveData([0, 1, 2], [0, 2, 4])
            });

        TestItemResult item = Assert.Single(execution.ItemResults);
        Assert.True(item.IsSuccess, item.Error);
        Assert.True(item.IsJudged);

        // ③ 被禁用的曲线链整体退出：不产曲线显示请求、不留「执行失败」的节点结果
        HashSet<string> totalChainIds = CollectDownstreamIds(graph, SourceOf(graph, "Total"));
        Assert.DoesNotContain(execution.CurveDisplayRequests, r => totalChainIds.Contains(r.NodeId));
        Assert.DoesNotContain(execution.NodeResults, r => totalChainIds.Contains(r.NodeId));

        // ④ 编辑器状态栏要能说清楚为什么这条链没结果
        Assert.Contains(GraphValidator.CollectDisabledNotices(graph), n => n.Contains("Total", StringComparison.Ordinal));
    }

    /// <summary>按 InputIds 反查某节点的全部下游节点 Id（含自身）；用于验证「一条链整体退出」。
    /// </summary>
    private static HashSet<string> CollectDownstreamIds(ProcessingGraphDefinition graph, GraphNode root)
    {
        HashSet<string> ids = [root.Id];
        bool grew = true;
        while (grew)
        {
            grew = false;
            foreach (GraphNode node in graph.Nodes)
            {
                if (!ids.Contains(node.Id) && node.InputIds.Any(ids.Contains))
                {
                    ids.Add(node.Id);
                    grew = true;
                }
            }
        }

        return ids;
    }

    /// <summary>覆盖全部算法族 + 滤波 + 计算项的富表格（校验器与参数键断言共用）。</summary>
    private static GraphTableDocument BuildRichTable()
    {
        GraphTableTestItemRow maxY = Row(1, "Y上峰", torque: "[2,8]", angle: "[10,80]", k: 1.5, b: 2);
        GraphTableTestItemRow avgY = Row(5, "Y均值", torque: "[2,8]", angle: "[10,80]");
        GraphTableTestItemRow maxX = Row(7, "X上峰", torque: "[2,8]", angle: "[10,80]");
        GraphTableTestItemRow avgX = Row(11, "X均值", torque: "[2,8]", angle: "[10,80]");
        GraphTableTestItemRow xByY = Row(14, "由Y查X", torque: "[2,8]", angle: "[10,80]");
        GraphTableTestItemRow yByX = Row(16, "由X查Y", torque: "[2,8]", angle: "[10,80]");
        GraphTableTestItemRow inflection = Row(20, "凹拐点", torque: "[2,8]", angle: "[10,80]");
        GraphTableTestItemRow extrema = Row(26, "谷值", torque: "[2,8]", angle: "[10,80]");
        GraphTableTestItemRow back = Row(3, "回程上峰", torque: "[2,8]", angle: "[10,80]");

        GraphTableCalculationRow calc = Calculation("计算一", k: 1.2, b: 0.5, judgeRange: "[0,100]");
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = maxY.SourceId, Axis = 2 });
        calc.Tokens.Add(new LegacyExpressionToken { Text = "+" });
        calc.Tokens.Add(new LegacyExpressionToken { IsVariable = true, TestId = maxX.SourceId, Axis = 1 });

        GraphTableDocument table = Table(
            new LegacyFilterSettings { Type = 3, Times = 2, CutoffFrequency = 15 },
            maxY, avgY, maxX, avgX, xByY, yByX, inflection, extrema, back);
        table.Calculations.Add(calc);
        table.OverallLevelSourceTestId = maxY.SourceId;
        return table;
    }

    private static GraphConversionResult Convert(LegacyFilterSettings filter, params GraphTableTestItemRow[] rows)
        => GraphTableConverter.Convert(Table(filter, rows), ModuleSources, CreateRegistry());

    /// <summary>按数据源键取数据源节点（生成器为模块声明的每条曲线都建源，不能直接断言唯一）。</summary>
    private static GraphNode SourceOf(ProcessingGraphDefinition graph, string inputKey)
        => Assert.Single(graph.Nodes, n => n.Kind == NodeKind.Source && n.InputKey == inputKey);

    /// <summary>按数据源键取档案级滤波节点（每个源各一个）。</summary>
    private static GraphNode FilterOf(ProcessingGraphDefinition graph, string inputKey)
    {
        GraphNode source = SourceOf(graph, inputKey);
        return Assert.Single(graph.Nodes, n => n.Kind == NodeKind.InputAdapter && n.InputIds.Contains(source.Id));
    }

    private static GraphTableDocument Table(LegacyFilterSettings filter, params GraphTableTestItemRow[] rows)
    {
        GraphTableDocument table = new() { ArchiveName = "测试档案", Filter = filter };
        table.TestItems.AddRange(rows);
        return table;
    }

    private static GraphTableTestItemRow Row(
        int code,
        string name,
        string torque = "[0,10]",
        string angle = "[0,90]",
        double k = 1d,
        double b = 0d,
        bool judge = true,
        bool enabled = true,
        IReadOnlyList<LevelRule>? levels = null)
    {
        return new GraphTableTestItemRow
        {
            SourceId = Guid.NewGuid(),
            SortNumber = 1,
            Name = name,
            TestTypeCode = code,
            TorqueRange = torque,
            AngleRange = angle,
            CompensationK = k,
            CompensationB = b,
            JudgeEnabled = judge,
            IsEnabled = enabled,
            Levels = levels is null ? [] : [.. levels]
        };
    }

    private static GraphTableCalculationRow Calculation(
        string name,
        double k = 1d,
        double b = 0d,
        string judgeRange = "")
    {
        return new GraphTableCalculationRow
        {
            SourceId = Guid.NewGuid(),
            SortNumber = 1,
            Name = name,
            CompensationK = k,
            CompensationB = b,
            JudgeRange = judgeRange
        };
    }

    /// <summary>真实内置工具注册表（与 AddBuiltinDataProcessingTools 对齐，拐点需注入分离器）。</summary>
    private static DataProcessingToolRegistry CreateRegistry()
    {
        DataProcessingToolRegistry registry = new();
        registry.Register(new MovingAverageFilterTool());
        registry.Register(new LowPassFilterTool());
        registry.Register(new ButterworthFilterTool());
        registry.Register(new GetCoordinateTool());
        registry.Register(new InflectionPointTool(new CompositeThresholdSeparator(new UnavailablePythonRunner())));
        registry.Register(new LocalExtremaTool());
        registry.Register(new SectionStatisticsTool());
        registry.Register(new SectionStatisticsEnhancedTool());
        registry.Register(new GetCoordinateEnhancedTool());
        registry.Register(new MathExpressionTool());
        registry.Register(new ValueCorrectionTool());
        registry.Register(new PointCorrectionTool());
        registry.Register(new CurveDisplayTool());
        registry.Register(new DataPersistenceTool());
        registry.Register(new CurvePersistenceTool());
        return registry;
    }

    /// <summary>去掉三个滤波工具（模拟「缺失滤波工具」的模块）。</summary>
    private static DataProcessingToolRegistry WithoutFilterTools(DataProcessingToolRegistry source)
    {
        DataProcessingToolRegistry registry = new();
        foreach (IDataProcessingTool tool in source.GetAll())
        {
            if (!tool.ToolId.StartsWith("Filter.", StringComparison.Ordinal))
            {
                registry.Register(tool);
            }
        }

        return registry;
    }

    /// <summary>Python 运行时不可用的执行器（分离器回退默认 Otsu，测试不触发子进程）。</summary>
    private sealed class UnavailablePythonRunner : IPythonOperatorRunner
    {
        public bool IsAvailable => false;

        public PythonOperationResult<T> Execute<T>(
            string scriptFileName,
            string functionName,
            object payload,
            CancellationToken cancellationToken = default)
            => PythonOperationResult<T>.Fail("测试替身：Python 不可用");
    }
}
