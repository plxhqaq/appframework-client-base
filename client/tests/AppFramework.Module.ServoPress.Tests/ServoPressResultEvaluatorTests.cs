// ============================================================================
//  文件：ServoPressResultEvaluatorTests.cs
//  说明：结果评估断言：默认最大压力数据链、显示单位投影、压机侧优先、稳态来源、
//        曲线持久化与压机判定项。
// ============================================================================

using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Registry;
using AppFramework.Data.Processing.Tools.Persistence;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

public sealed class ServoPressResultEvaluatorTests
{
    private static ProcessingGraphEngine CreateEngine(bool withPersistenceTool = true)
    {
        DataProcessingToolRegistry registry = new();
        if (withPersistenceTool)
        {
            registry.Register(new DataPersistenceTool());
        }
        return new ProcessingGraphEngine(registry);
    }

    private static ProcessingGraphDefinition DefaultGraphWithRange(string? range)
    {
        ProcessingGraphDefinition graph = ServoPressDataChainDefaults.CreateDefaultGraph();
        graph.Nodes.First(n => n.Id == ServoPressDataChainDefaults.DefaultOutputNodeId).JudgeRange = range;
        return graph;
    }

    private static ServoPressProfileSection ProfileWithSinglePressureStep(int pressureMin = -10, int pressureMax = 999999)
    {
        return new ServoPressProfileSection
        {
            Steps =
            [
                new ServoPressStep
                {
                    StepSortNumber = 1,
                    StepInstructioMode = (int)ServoStepInstructionMode.PressureMode,
                    StepTriggerConditions = (int)ServoStepTriggerCondition.StartSignalTrigger,
                    StepCompletionConditions = (int)ServoStepCompletionCondition.ReachTheTargetPosition,
                    StepTargetPressure = 1000,
                    StepPositiosMin = 0,
                    StepPositiosMax = 999999,
                    StepPressureMin = pressureMin,
                    StepPressureMax = pressureMax
                }
            ]
        };
    }

    private static ServoPressSnapshot OkSnapshot(double maxKg = 1500, double endKg = 1400)
    {
        return new ServoPressSnapshot
        {
            State = (int)ServoDriverState.StandbyAuto,
            CurrentStep = 1,
            NgCode = 0,
            MaxPressureKg = maxKg,
            EndPressureKg = endKg,
            MaxPositionMm = 12.56,
            EndPositionMm = 12.34,
            PeakTorquePercent = 18,
            TaskDurationMs = 3456,
            CurveCaptureSignal = 0,
            ResultBlockFresh = true,
            SampledAt = DateTime.Now,
            SampledAtLocal = DateTimeOffset.Now
        };
    }

    private static CurveData Curve() => new([10.0, 11.0, 12.0], [0.0, 800.0, 1500.0], [0.0, 100.0, 200.0]);

    [Fact]
    public void DefaultGraph_HasSourceOutputPersistenceAndScalarSourceKind()
    {
        ProcessingGraphDefinition graph = ServoPressDataChainDefaults.CreateDefaultGraph();
        Assert.Equal(3, graph.Nodes.Count);
        GraphNode source = graph.Nodes.Single(n => n.Kind == NodeKind.Source);
        Assert.Equal("MaxPressure", source.InputKey);
        Assert.Equal(DataKind.Value, source.SourceKind);
        GraphNode output = graph.Nodes.Single(n => n.Kind == NodeKind.Output);
        Assert.Equal(ServoPressDataChainDefaults.DefaultOutputNodeId, output.Id);
        Assert.Equal("最大压力", output.Name);
        Assert.Null(output.JudgeRange);
        Assert.Contains(source.Id, output.InputIds);
        GraphNode persist = graph.Nodes.Single(n => n.Kind == NodeKind.Persistence);
        Assert.Equal("Persist.DataSink", persist.ToolId);
        Assert.Contains(output.Id, persist.InputIds);
    }

    [Fact]
    public void Evaluate_PressOk_DefaultGraph_ProjectsDisplayUnitAndPersistsCurve()
    {
        ServoPressStationSection station = ServoPressStationSection.CreateDefault(); // N, 1 decimal
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange(null),
            ProfileWithSinglePressureStep(),
            Curve(),
            OkSnapshot(),
            [],
            station);

        Assert.Equal(ServoPressPressResult.Ok, eval.PressResult);
        Assert.True(eval.SoftwareJudgmentApplied);
        Assert.Equal("software", eval.JudgeSource);
        Assert.True(eval.ExecutionResult.OverallOk);
        TestItemResult item = Assert.Single(eval.ExecutionResult.ItemResults);
        Assert.Equal("最大压力", item.ItemName);
        Assert.Equal(1500 * 9.80665, item.Value!.Value, 3);
        Assert.Equal("N", item.Unit);
        Assert.False(item.IsJudged); // 默认无范围：只显示/持久化
        Assert.True(item.IsOk);
        Assert.True(item.ShouldPersist);

        PersistenceRequest persist = Assert.Single(eval.ExecutionResult.PersistenceRequests);
        Assert.Contains(persist.Entries, e => e.Kind == DataKind.Curve && e.SourceName == "压力-位移");
        PersistenceEntry curveEntry = persist.Entries.Single(e => e.Kind == DataKind.Curve);
        Assert.Equal([10.0, 11.0, 12.0], curveEntry.Curve!.X);
        Assert.Equal(1500 * 9.80665, curveEntry.Curve!.Y[2], 3);
        Assert.Equal([0.0, 100.0, 200.0], curveEntry.Curve!.Time!);
    }

    [Fact]
    public void Evaluate_PressOk_SoftwareRangeNg_MarksSoftwareNg()
    {
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange("[1000,1400]"),
            ProfileWithSinglePressureStep(),
            Curve(),
            OkSnapshot(maxKg: 1500, endKg: 1400),
            [],
            ServoPressStationSection.CreateDefault());

        Assert.Equal(ServoPressPressResult.Ok, eval.PressResult);
        Assert.True(eval.SoftwareJudgmentApplied);
        Assert.False(eval.ExecutionResult.OverallOk);
        TestItemResult item = Assert.Single(eval.ExecutionResult.ItemResults);
        Assert.True(item.IsJudged);
        Assert.False(item.IsOk);
        Assert.Equal(1000 * 9.80665, item.MinValue!.Value, 3);
        Assert.Equal(1400 * 9.80665, item.MaxValue!.Value, 3);
    }

    [Fact]
    public void Evaluate_PressNg_OverridesSoftwarePassAndSuppressesRangeJudgment()
    {
        ServoPressSnapshot ng = OkSnapshot() with { State = (int)ServoDriverState.ProductNg, NgCode = 40, OutputFunctionStateBits = 1 << 3 };
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange("[1000,2000]"), // 软件范围本可通过
            ProfileWithSinglePressureStep(),
            Curve(),
            ng,
            [],
            ServoPressStationSection.CreateDefault());

        Assert.Equal(ServoPressPressResult.Ng, eval.PressResult);
        Assert.False(eval.SoftwareJudgmentApplied);
        Assert.Equal("press", eval.JudgeSource);
        Assert.Equal(40, eval.NgCode);
        Assert.False(eval.ExecutionResult.OverallOk);
        // 压机判定项 + 数据链测量项
        Assert.Equal(2, eval.ExecutionResult.ItemResults.Count);
        TestItemResult pressItem = eval.ExecutionResult.ItemResults[0];
        Assert.Equal("压机判定", pressItem.ItemName);
        Assert.True(pressItem.IsJudged);
        Assert.False(pressItem.IsOk);
        Assert.Contains("40", pressItem.StringValue);
        TestItemResult dataItem = eval.ExecutionResult.ItemResults[1];
        Assert.Equal("最大压力", dataItem.ItemName);
        Assert.False(dataItem.IsJudged);
        Assert.True(dataItem.IsOk);
        Assert.NotNull(dataItem.Value);
        Assert.True(dataItem.ShouldPersist);
    }

    [Fact]
    public void Evaluate_PressOk_SoftwareRangeOk_IsOverallOk()
    {
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange("[1000,2000]"),
            ProfileWithSinglePressureStep(),
            Curve(),
            OkSnapshot(maxKg: 1500, endKg: 1400),
            [],
            ServoPressStationSection.CreateDefault());

        Assert.Equal(ServoPressPressResult.Ok, eval.PressResult);
        Assert.True(eval.SoftwareJudgmentApplied);
        Assert.True(eval.ExecutionResult.OverallOk);
    }

    [Fact]
    public void Evaluate_PressUnknownFaultCode_BlocksSoftwarePass()
    {
        ServoPressSnapshot bad = OkSnapshot() with { NgCode = 99 };
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange("[1000,2000]"), // 软件范围本可通过
            ProfileWithSinglePressureStep(),
            Curve(),
            bad,
            [],
            ServoPressStationSection.CreateDefault());

        Assert.Equal(ServoPressPressResult.Abnormal, eval.PressResult);
        Assert.False(eval.SoftwareJudgmentApplied);
        Assert.Equal("press", eval.JudgeSource);
        Assert.False(eval.ExecutionResult.OverallOk);
        Assert.Contains("99", eval.PressReason);
    }

    [Theory]
    [InlineData(1 << 0)] // 报警输出
    [InlineData(1 << 5)] // 报警灯
    public void Evaluate_PressAlarmSignalWithoutNgCode_BlocksSoftwarePass(int outputBits)
    {
        ServoPressSnapshot bad = OkSnapshot() with { NgCode = 0, OutputFunctionStateBits = outputBits };
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange("[1000,2000]"), // 软件范围本可通过
            ProfileWithSinglePressureStep(),
            Curve(),
            bad,
            [],
            ServoPressStationSection.CreateDefault());

        Assert.Equal(ServoPressPressResult.Abnormal, eval.PressResult);
        Assert.False(eval.SoftwareJudgmentApplied);
        Assert.Equal("press", eval.JudgeSource);
        Assert.False(eval.ExecutionResult.OverallOk);
        Assert.Contains("报警", eval.PressReason);
    }

    [Fact]
    public void Evaluate_PressFaultStateWithoutNgCode_BlocksSoftwarePass()
    {
        ServoPressSnapshot bad = OkSnapshot() with
        {
            State = (int)ServoDriverState.EmergencyStop,
            NgCode = 0
        };
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange("[1000,2000]"),
            ProfileWithSinglePressureStep(),
            Curve(),
            bad,
            [],
            ServoPressStationSection.CreateDefault());

        Assert.Equal(ServoPressPressResult.Abnormal, eval.PressResult);
        Assert.False(eval.SoftwareJudgmentApplied);
        Assert.False(eval.ExecutionResult.OverallOk);
    }

    [Fact]
    public void Evaluate_PressAbnormalMaterialInspectionCode51()
    {
        ServoPressSnapshot bad = OkSnapshot() with { State = (int)ServoDriverState.StandbyAuto, NgCode = 51 };
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange(null),
            ProfileWithSinglePressureStep(),
            Curve(),
            bad,
            [],
            ServoPressStationSection.CreateDefault());

        Assert.Equal(ServoPressPressResult.Abnormal, eval.PressResult);
        Assert.Equal(51, eval.NgCode);
        Assert.False(eval.SoftwareJudgmentApplied);
        Assert.Contains("无物料", eval.PressReason);
    }

    [Fact]
    public void Evaluate_WithoutResultBlock_FallsBackToSoftwareSampleAndMarksSource()
    {
        ServoPressSnapshot stale = OkSnapshot() with { ResultBlockFresh = false, MaxPressureKg = 0, EndPressureKg = 0 };
        List<ServoPressStepSample> samples =
        [
            new ServoPressStepSample { StepNumber = 1 }
        ];
        samples[0].Observe(500, 10);
        samples[0].Observe(900, 12);
        samples[0].Close();

        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange(null),
            ProfileWithSinglePressureStep(),
            Curve(),
            stale,
            samples,
            ServoPressStationSection.CreateDefault());

        Assert.False(eval.StableValuesFromPressRegisters);
        Assert.Equal(1500, eval.MaxPressureKg, 3); // 采样最大压力 900，曲线最大 1500；取曲线最大值
        Assert.Equal(1500 * 9.80665, eval.ExecutionResult.ItemResults[0].Value!.Value, 3);
    }

    [Fact]
    public void Evaluate_KgUnitKeepsBaseValues()
    {
        ServoPressStationSection station = ServoPressStationSection.CreateDefault();
        station.PressureUnitMode = ServoPressureUnitMode.Kilogram;
        station.PressureDecimals = 2;
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange("[1000,2000]"),
            ProfileWithSinglePressureStep(),
            Curve(),
            OkSnapshot(1500, 1400),
            [],
            station);
        TestItemResult item = Assert.Single(eval.ExecutionResult.ItemResults);
        Assert.Equal(1500, item.Value);
        Assert.Equal("kg", item.Unit);
        Assert.Equal(1000, item.MinValue);
        Assert.Equal(2000, item.MaxValue);
        Assert.True(eval.ExecutionResult.OverallOk);
    }

    [Fact]
    public void Evaluate_CustomUnitFactorAppliedToValuesAndRanges()
    {
        ServoPressStationSection station = ServoPressStationSection.CreateDefault();
        station.PressureUnitMode = ServoPressureUnitMode.Custom;
        station.CustomPressureUnitName = "kN";
        station.CustomPressureUnitFactor = 0.00980665;
        station.PressureDecimals = 4;
        ServoPressEvaluation eval = ServoPressResultEvaluator.Evaluate(
            CreateEngine(),
            DefaultGraphWithRange("[1000,2000]"),
            ProfileWithSinglePressureStep(),
            Curve(),
            OkSnapshot(1500, 1400),
            [],
            station);
        TestItemResult item = Assert.Single(eval.ExecutionResult.ItemResults);
        Assert.Equal(1500 * 0.00980665, item.Value!.Value, 4);
        Assert.Equal("kN", item.Unit);
        Assert.Equal(1000 * 0.00980665, item.MinValue!.Value, 4);
        Assert.Equal(2000 * 0.00980665, item.MaxValue!.Value, 4);
    }
}
