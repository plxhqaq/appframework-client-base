// ============================================================================
//  文件：ServoPressResultComposerTests.cs
//  说明：结果合成器断言（实施计划 §8.1「正常/未观测/PLC NG/超时」）。
//        合成器是「逐步采样切片 → 每步两项测试项 + 总结果 + 曲线原始点持久化请求」
//        的唯一单点。改坏任何一处都是静默数据错误：项名/NodeId/次序错 → 历史记录与
//        上传项错位；判定口径错 → 漏放不良品或误杀合格品；曲线请求丢 → 曲线无法重建。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Tests;

/// <summary>
/// <see cref="ServoPressResultComposer.Compose"/> 的行为断言
/// （纯函数；internal 的 Observe/Close 经 InternalsVisibleTo 开放）。
/// </summary>
public sealed class ServoPressResultComposerTests
{
    /// <summary>造一个已封步的采样切片（每条采样 = 一次轮询到该步）</summary>
    private static ServoPressStepSample Sample(int stepNumber, params (int Pressure, int Position)[] samples)
    {
        ServoPressStepSample sample = new()
        {
            StepNumber = stepNumber,
            StartedAt = DateTime.Now.AddMilliseconds(-250),
        };

        foreach ((int pressure, int position) in samples)
        {
            sample.Observe(pressure, position);
        }

        sample.Close();
        return sample;
    }

    /// <summary>造一个带判定的步序定义</summary>
    private static ServoPressStep Step(
        int number,
        string name,
        int pressureMin = -10,
        int pressureMax = 999999,
        int positionMin = 0,
        int positionMax = 999999) => new()
        {
            StepSortNumber = number,
            StepName = name,
            StepPressureMin = pressureMin,
            StepPressureMax = pressureMax,
            StepPositiosMin = positionMin,
            StepPositiosMax = positionMax,
        };

    private static ServoPressStationSection Station(ServoPressureUnit unit = ServoPressureUnit.N) =>
        new() { PressureUnit = unit };

    [Fact]
    public void Compose_ObservedStep_ProducesPressureAndDisplacementItems()
    {
        ServoPressProfileSection profile = new()
        {
            Steps = [Step(1, "预压", pressureMin: 1000, pressureMax: 2000, positionMin: 4000, positionMax: 9000)],
        };

        ServoPressStepSample sample = Sample(1, (1200, 5000), (1500, 8000), (1400, 7500));

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile,
            [sample],
            ([5.0, 8.0, 7.5], [1200.0, 1500.0, 1400.0]),
            Station(),
            plcNg: false);

        Assert.Equal(2, result.ItemResults.Count);
        Assert.True(result.OverallOk);
        Assert.False(result.IsEmptyCurve);

        TestItemResult pressure = result.ItemResults[0];
        Assert.Equal("预压_Pressure", pressure.ItemName);
        Assert.Equal("ServoPressStep1", pressure.NodeId);
        Assert.Equal(1, pressure.SortNumber);
        Assert.Equal(1500, pressure.Value!.Value);          // 该步最大压力
        Assert.Equal("N", pressure.Unit);                   // 单位来自工位设置段
        Assert.Equal("压力(N)", pressure.ValueLabel);
        Assert.Equal(1000, pressure.MinValue!.Value);
        Assert.Equal(2000, pressure.MaxValue!.Value);
        Assert.Equal("预压", pressure.Remark);
        Assert.NotNull(pressure.ElapsedMs);
        Assert.Equal(7.5, pressure.XValue!.Value, 9);       // X 通道 = 该步结束位置（末次采样 7500 → 7.5mm）
        Assert.Equal(ServoPressResultComposer.DisplacementLabel, pressure.XLabel);
        Assert.Equal(OutputAxis.X, pressure.OutputAxis);
        Assert.True(pressure.IsSuccess);
        Assert.Null(pressure.Error);
        Assert.True(pressure.IsJudged);
        Assert.True(pressure.IsOk);
        Assert.True(pressure.ShouldPersist);

        TestItemResult displacement = result.ItemResults[1];
        Assert.Equal("预压_Displacement", displacement.ItemName);
        Assert.Equal("ServoPressStep1", displacement.NodeId);
        Assert.Equal(2, displacement.SortNumber);
        Assert.Equal(7.5, displacement.Value!.Value, 9);    // 该步结束位置 mm（0.001mm → mm）
        Assert.Equal("mm", displacement.Unit);
        Assert.Equal(4.0, displacement.MinValue!.Value, 9);
        Assert.Equal(9.0, displacement.MaxValue!.Value, 9);
        Assert.Equal("预压", displacement.Remark);
        Assert.True(displacement.IsJudged);
        Assert.True(displacement.IsOk);
    }

    [Fact]
    public void Compose_CurvePoints_ArePersistedAsRawCurveData()
    {
        ServoPressProfileSection profile = new() { Steps = [Step(1, "预压")] };
        double[] x = [1.5, 2.5, 3.5];
        double[] y = [111, 222, 333];

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile, [Sample(1, (111, 1500), (333, 3500))], (x, y), Station(), plcNg: false);

        PersistenceRequest request = Assert.Single(result.PersistenceRequests);
        Assert.Equal(ServoPressResultComposer.CurveNodeId, request.NodeId);
        Assert.Equal(ServoPressResultComposer.CurveNodeName, request.NodeName);
        Assert.False(request.SaveScreenshot);   // 图不落库：只存原始点，按需重建

        PersistenceEntry entry = Assert.Single(request.Entries);
        Assert.Equal(DataKind.Curve, entry.Kind);
        Assert.Equal(ServoPressResultComposer.CurveSourceName, entry.SourceName);
        Assert.True(entry.ExportToXlsx);
        Assert.NotNull(entry.Curve);
        Assert.Equal(x, entry.Curve!.X);
        Assert.Equal(y, entry.Curve.Y);
    }

    [Fact]
    public void Compose_EmptyCurve_StillEmitsPersistenceRequest()
    {
        // 边界：PLC 未给出采集信号（无曲线点）时也要有曲线节点，
        // 否则历史记录页不出现该曲线页签，现场无从判断「是没采到还是没保存」
        ServoPressProfileSection profile = new() { Steps = [Step(1, "预压")] };

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile, [Sample(1, (100, 1000))], ([], []), Station(), plcNg: false);

        PersistenceRequest request = Assert.Single(result.PersistenceRequests);
        Assert.Empty(Assert.Single(request.Entries).Curve!.X);
        Assert.False(result.IsEmptyCurve);
    }

    [Fact]
    public void Compose_UnobservedStep_IsNotJudgedAndDoesNotDragOverallNg()
    {
        // 步序跳变快于轮询：某步没被采样到。该项 IsJudged=false / IsOk=true，
        // 总结果以 PLC 的 OK/NG 信号为准，不因「漏采样」误杀合格品
        ServoPressProfileSection profile = new()
        {
            Steps =
            [
                Step(1, "预压", pressureMin: 1000, pressureMax: 2000),
                Step(2, "保压", pressureMin: 1000, pressureMax: 2000),
            ],
        };

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile, [Sample(1, (1500, 1000))], ([], []), Station(), plcNg: false);

        Assert.Equal(4, result.ItemResults.Count);
        Assert.True(result.OverallOk);

        TestItemResult missing = result.ItemResults[2];
        Assert.Equal("保压_Pressure", missing.ItemName);
        Assert.False(missing.IsSuccess);
        Assert.False(missing.IsJudged);
        Assert.True(missing.IsOk);
        Assert.Null(missing.Value);
        Assert.Null(missing.XValue);
        Assert.NotNull(missing.Error);   // 记录「未观测到该步」，便于现场定位漏采样
    }

    [Fact]
    public void Compose_PlcNg_MarksEveryObservedItemNg()
    {
        ServoPressProfileSection profile = new()
        {
            Steps = [Step(1, "预压", pressureMin: 1000, pressureMax: 2000)],
        };

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile, [Sample(1, (1500, 1000))], ([], []), Station(), plcNg: true);

        Assert.False(result.OverallOk);
        Assert.All(result.ItemResults, item => Assert.False(item.IsOk));
    }

    [Fact]
    public void Compose_ThresholdViolation_MarksItemNg()
    {
        ServoPressProfileSection profile = new()
        {
            Steps = [Step(1, "预压", pressureMin: 1000, pressureMax: 2000)],
        };

        // 最大压力 2500 超过上限 2000
        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile, [Sample(1, (2500, 1000))], ([], []), Station(), plcNg: false);

        Assert.False(result.OverallOk);
        Assert.False(result.ItemResults[0].IsOk);
        Assert.True(result.ItemResults[1].IsOk);   // 位移未设判定 → 不参与 NG
        Assert.False(result.ItemResults[1].IsJudged);
    }

    [Fact]
    public void Compose_WithoutJudgeThresholds_ItemsAreRecordedButNotJudged()
    {
        // 老程序缺省阈值（位置 0..999999、压力 -10..999999）视为「不限」：
        // 记录数值与耗时，但不参与判定，也不拖总结果
        ServoPressProfileSection profile = new() { Steps = [Step(1, "预压")] };

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile, [Sample(1, (4321, 1234))], ([], []), Station(), plcNg: false);

        Assert.True(result.OverallOk);
        Assert.All(result.ItemResults, item =>
        {
            Assert.True(item.IsSuccess);
            Assert.False(item.IsJudged);
            Assert.True(item.IsOk);
            Assert.Null(item.MinValue);
            Assert.Null(item.MaxValue);
        });
    }

    [Fact]
    public void Compose_NullProfile_SynthesizesFromObservedSteps()
    {
        // 无档案（或档案无步序）时按已观测步合成，保证记录不丢
        GraphExecutionResult result = ServoPressResultComposer.Compose(
            null,
            [Sample(3, (700, 2000))],
            ([], []),
            Station(),
            plcNg: false);

        Assert.Equal(2, result.ItemResults.Count);
        Assert.Equal("步序3_Pressure", result.ItemResults[0].ItemName);
        Assert.Equal(700, result.ItemResults[0].Value!.Value);
        Assert.True(result.OverallOk);
    }

    [Fact]
    public void Compose_PressureUnit_FlowsIntoLabelAndUnit()
    {
        ServoPressProfileSection profile = new() { Steps = [Step(1, "预压")] };

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile, [Sample(1, (1500, 1000))], ([], []), Station(ServoPressureUnit.KN), plcNg: false);

        Assert.Equal("kN", result.ItemResults[0].Unit);
        Assert.Equal("压力(kN)", result.ItemResults[0].ValueLabel);
        Assert.Equal("mm", result.ItemResults[1].Unit);
    }

    [Fact]
    public void Compose_ItemContract_NamesNodeIdsAndOrderAreStable()
    {
        // 项名/NodeId/次序是持久化列关联与上传通道映射的契约，被改即静默错位
        ServoPressProfileSection profile = new()
        {
            Steps = [Step(1, "预压"), Step(2, "保压")],
        };

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile,
            [Sample(1, (100, 1000)), Sample(2, (200, 2000))],
            ([], []),
            Station(),
            plcNg: false);

        Assert.Equal(
            ["预压_Pressure", "预压_Displacement", "保压_Pressure", "保压_Displacement"],
            result.ItemResults.Select(item => item.ItemName).ToArray());
        Assert.Equal(
            ["ServoPressStep1", "ServoPressStep1", "ServoPressStep2", "ServoPressStep2"],
            result.ItemResults.Select(item => item.NodeId).ToArray());
        Assert.Equal([1, 2, 3, 4], result.ItemResults.Select(item => item.SortNumber).ToArray());
    }

    [Fact]
    public void Compose_SameStepSampledTwice_KeepsLastSampleStatistics()
    {
        // 采样器可能对同一步产生多条切片（掉步重入）：以字典后写入者为准，不重复产出测试项
        ServoPressProfileSection profile = new() { Steps = [Step(1, "预压")] };

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile,
            [Sample(1, (100, 1000)), Sample(1, (900, 3000))],
            ([], []),
            Station(),
            plcNg: false);

        Assert.Equal(2, result.ItemResults.Count);
        Assert.Equal(900, result.ItemResults[0].Value!.Value);
        Assert.Equal(3.0, result.ItemResults[1].Value!.Value, 9);
    }

    [Fact]
    public void Compose_ElapsedMs_CarriesStepDuration()
    {
        ServoPressProfileSection profile = new() { Steps = [Step(1, "预压")] };

        GraphExecutionResult result = ServoPressResultComposer.Compose(
            profile, [Sample(1, (100, 1000))], ([], []), Station(), plcNg: false);

        Assert.All(result.ItemResults, item =>
        {
            Assert.NotNull(item.ElapsedMs);
            Assert.True(item.ElapsedMs!.Value >= 200);   // StartedAt 回拨 250ms（留调度余量）
        });
    }
}
