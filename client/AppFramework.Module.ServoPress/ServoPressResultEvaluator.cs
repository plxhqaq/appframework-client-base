// ============================================================================
//  文件：ServoPressResultEvaluator.cs
//  说明：伺服压机结果评估（替代旧 ServoPressResultComposer）。
//        规则（审计确认）：
//          1) 压机侧结果优先：压机 NG/异常（含任何未识别故障码、报警输出/报警灯、故障状态）
//             → 最终 NG/异常，数据链仍计算并保存测量值，但不启用软件范围判定
//             （ItemResults 的 IsJudged=false）；另加一条判定项“压机判定”供展示/上传；
//          2) 压机 OK 才执行数据链范围判定：最终结果=数据链 OverallOk；无判定范围时按 OK 处理；
//          3) 数据链输入统一基准单位：PressCurve（X=位置mm，Y=压力kg，Time=ms）、
//             MaxPressure / FinalPressure（稳态标量，kg）；
//          4) 输出投影为当前显示单位（kg/N/自定义），写回范围/上下限（MinValue/MaxValue）；
//          5) 始终持久化实时曲线与标记持久化的数据链测试项。
// ============================================================================

using AppFramework.Data.Processing.Engine;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress;

public enum ServoPressPressResult
{
    Ok = 0,
    Ng = 1,
    Abnormal = 2
}

public sealed record ServoPressEvaluation(
    GraphExecutionResult ExecutionResult,
    ServoPressPressResult PressResult,
    int NgCode,
    string PressReason,
    bool SoftwareJudgmentApplied,
    string JudgeSource,
    double MaxPressureKg,
    double FinalPressureKg,
    bool StableValuesFromPressRegisters,
    int PeakTorquePercent,
    long TaskDurationMs);

public static class ServoPressResultEvaluator
{
    public const string PressResultItemName = "压机判定";
    public const string CurveSourceName = "压力-位移";
    public const string CurveNodeId = "ServoPressCurve";

    private static readonly HashSet<int> AbnormalNgCodes =
    [
        3, 4, 5, 6, 7, 9, 10, 11, 12, 13, 14, 15, 16, 17, 50, 51
    ];

    private static readonly HashSet<int> ProductNgCodes = [18, 40, 41, 42, 43];

    /// <summary>按压机快照与运行中止原因分类压机侧结果。</summary>
    public static ServoPressPressResult ClassifyPress(ServoPressSnapshot snapshot, string? abortReason, out string reason)
    {
        int state = snapshot.State;
        int code = snapshot.NgCode;

        if (!string.IsNullOrWhiteSpace(abortReason))
        {
            if (snapshot.IsFaultState || snapshot.IsAlarmOutput || snapshot.IsAlarmLamp)
            {
                reason = code != 0 ? $"{abortReason}；{FormatNgCode(code)}" : abortReason;
                return ServoPressPressResult.Abnormal;
            }
            if (state == (int)ServoDriverState.ProductNg || snapshot.IsNgSignal)
            {
                reason = code != 0 ? $"{abortReason}；{FormatNgCode(code)}" : abortReason;
                return ServoPressPressResult.Ng;
            }
            reason = abortReason;
            return ServoPressPressResult.Abnormal;
        }

        if (state is (int)ServoDriverState.Pause
            or (int)ServoDriverState.EmergencyStop
            or (int)ServoDriverState.LightCurtainTrigger
            or (int)ServoDriverState.ServoError
            || snapshot.IsAlarmOutput
            || snapshot.IsAlarmLamp
            || AbnormalNgCodes.Contains(code))
        {
            reason = code != 0
                ? FormatNgCode(code)
                : snapshot.IsAlarmOutput || snapshot.IsAlarmLamp
                    ? "压机报警信号有效"
                    : FormatState(state);
            return ServoPressPressResult.Abnormal;
        }

        if (state == (int)ServoDriverState.ProductNg || snapshot.IsNgSignal || ProductNgCodes.Contains(code))
        {
            reason = code != 0 ? FormatNgCode(code) : FormatState(state);
            return ServoPressPressResult.Ng;
        }

        // 未收录的非零故障码同样视为压机异常，禁止落入 OK 后由软件判定放行
        if (code != 0)
        {
            reason = FormatNgCode(code);
            return ServoPressPressResult.Abnormal;
        }

        reason = string.Empty;
        return ServoPressPressResult.Ok;
    }

    private static string FormatNgCode(int code) =>
        code == 0 ? "压机 NG" : $"压机NG代码 {code}：{ServoPressEnumText.ToFaultDisplayText(code)}";

    private static string FormatState(int state) => $"压机状态码 {state}";

    /// <summary>评估一次测试结果。</summary>
    public static ServoPressEvaluation Evaluate(
        ProcessingGraphEngine engine,
        ProcessingGraphDefinition? graph,
        ServoPressProfileSection? profile,
        CurveData curveKg,
        ServoPressSnapshot snapshot,
        IReadOnlyList<ServoPressStepSample> stepSamples,
        ServoPressStationSection station,
        string? abortReason = null)
    {
        ArgumentNullException.ThrowIfNull(engine);
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(stepSamples);
        ArgumentNullException.ThrowIfNull(station);

        ServoPressUnitConverter converter = station.UnitConverter;
        ServoPressPressResult pressResult = ClassifyPress(snapshot, abortReason, out string pressReason);
        int ngCode = snapshot.NgCode;
        int peakTorque = snapshot.PeakTorquePercent;
        long taskDurationMs = snapshot.TaskDurationMs;

        // 稳态值：优先结果块（压机稳态读取）；结果块未取到时按步序/曲线采样降级推导并标记来源
        bool fromRegisters = snapshot.ResultBlockFresh;
        double maxPressureKg;
        double finalPressureKg;
        if (fromRegisters)
        {
            maxPressureKg = snapshot.MaxPressureKg;
            finalPressureKg = snapshot.EndPressureKg;
        }
        else
        {
            double maxSample = stepSamples.Count > 0 ? stepSamples.Max(s => s.MaxPressureKg) : double.MinValue;
            if (curveKg.Count > 0)
            {
                double curveMax = curveKg.Y.Max();
                maxSample = maxSample == double.MinValue ? curveMax : Math.Max(maxSample, curveMax);
            }
            maxPressureKg = maxSample == double.MinValue ? 0 : maxSample;
            finalPressureKg = curveKg.Count > 0 ? curveKg.Y[^1] : (stepSamples.Count > 0 ? stepSamples[^1].EndPressureKg : 0);
        }

        ProcessingGraphDefinition effectiveGraph = graph is { Nodes.Count: > 0 }
            ? graph
            : ServoPressDataChainDefaults.CreateDefaultGraph();

        GraphInputSet inputs = new(
            new Dictionary<string, CurveData>(StringComparer.Ordinal)
            {
                [ServoPressDataChainDefaults.PressCurveKey] = curveKg
            },
            new Dictionary<string, double>(StringComparer.Ordinal)
            {
                [ServoPressDataChainDefaults.MaxPressureKey] = maxPressureKg,
                [ServoPressDataChainDefaults.FinalPressureKey] = finalPressureKg
            });

        GraphExecutionResult rawResult;
        try
        {
            rawResult = engine.Execute(effectiveGraph, inputs);
        }
        catch (Exception ex)
        {
            rawResult = new GraphExecutionResult
            {
                OverallOk = false,
                ItemResults =
                [
                    new TestItemResult
                    {
                        ItemName = "数据链执行失败",
                        NodeId = "error",
                        IsSuccess = false,
                        Error = ex.Message,
                        IsOk = false,
                        IsJudged = true,
                        SortNumber = 1
                    }
                ]
            };
        }

        Dictionary<string, GraphNode> nodesById = effectiveGraph.Nodes.ToDictionary(n => n.Id, StringComparer.Ordinal);
        List<TestItemResult> projected = [];
        bool pressOk = pressResult == ServoPressPressResult.Ok;
        bool softwareJudgmentApplied = pressOk;

        foreach (TestItemResult item in rawResult.ItemResults)
        {
            TestItemResult projectedItem = ProjectItem(item, nodesById, converter, taskDurationMs, pressOk);
            projected.Add(projectedItem);
        }

        if (!pressOk)
        {
            if (projected.Count == 0)
            {
                projected.Add(new TestItemResult
                {
                    ItemName = "最大压力",
                    NodeId = ServoPressDataChainDefaults.DefaultOutputNodeId,
                    Value = converter.FromKg(maxPressureKg),
                    Unit = converter.UnitName,
                    IsSuccess = true,
                    IsJudged = false,
                    IsOk = true,
                    OutputAxis = OutputAxis.None,
                    SortNumber = 1,
                    ShouldPersist = true,
                    Remark = "压机侧未通过，软件范围判定未启用"
                });
            }

            string label = pressResult == ServoPressPressResult.Ng ? "NG" : "异常";
            projected.Insert(0, new TestItemResult
            {
                ItemName = PressResultItemName,
                NodeId = "press_result",
                IsSuccess = true,
                IsJudged = true,
                IsOk = false,
                StringValue = $"{label}：{pressReason}",
                Remark = pressReason,
                OutputAxis = OutputAxis.None,
                SortNumber = 0,
                ShouldPersist = true,
                ElapsedMs = taskDurationMs > 0 ? taskDurationMs : null
            });
        }

        bool overallOk = pressOk && rawResult.OverallOk;
        List<PersistenceEntry> entries = [];
        foreach (TestItemResult item in projected.Where(i => i.ShouldPersist))
        {
            entries.Add(new PersistenceEntry
            {
                SourceName = item.ItemName,
                Kind = DataKind.TestItem,
                TestItem = item
            });
        }

        // 始终保存实时压力-位移曲线（显示单位 Y）
        if (curveKg.Count > 0)
        {
            double[] displayY = new double[curveKg.Count];
            for (int i = 0; i < displayY.Length; i++)
            {
                displayY[i] = converter.FromKg(curveKg.Y[i]);
            }
            entries.Add(new PersistenceEntry
            {
                SourceName = CurveSourceName,
                Kind = DataKind.Curve,
                Curve = new CurveData([.. curveKg.X], displayY, curveKg.Time is null ? null : [.. curveKg.Time]),
                ExportToXlsx = true
            });
        }

        PersistenceRequest persistence = new()
        {
            NodeId = CurveNodeId,
            NodeName = "压机测试数据",
            SaveScreenshot = false,
            Entries = entries
        };

        GraphExecutionResult executionResult = new()
        {
            ItemResults = [.. projected.OrderBy(i => i.SortNumber)],
            NodeResults = rawResult.NodeResults,
            OverallOk = overallOk,
            OverallLevel = pressOk ? rawResult.OverallLevel : null,
            OverallLevelTextColor = pressOk ? rawResult.OverallLevelTextColor : null,
            OverallLevelBackgroundColor = pressOk ? rawResult.OverallLevelBackgroundColor : null,
            IsEmptyCurve = false,
            PersistenceRequests = [persistence],
            CurveDisplayRequests = rawResult.CurveDisplayRequests
        };

        return new ServoPressEvaluation(
            executionResult,
            pressResult,
            ngCode,
            pressReason,
            softwareJudgmentApplied,
            pressOk ? "software" : "press",
            maxPressureKg,
            finalPressureKg,
            fromRegisters,
            peakTorque,
            taskDurationMs);
    }

    private static TestItemResult ProjectItem(
        TestItemResult item,
        IReadOnlyDictionary<string, GraphNode> nodesById,
        ServoPressUnitConverter converter,
        long taskDurationMs,
        bool pressOk)
    {
        double? value = item.Value.HasValue ? converter.FromKg(item.Value.Value) : null;
        double? yValue = item.YValue.HasValue ? converter.FromKg(item.YValue.Value) : item.YValue;
        double? min = null;
        double? max = null;
        if (nodesById.TryGetValue(item.NodeId, out GraphNode? node))
        {
            RangeCollection range = RangeCollection.Parse(node.JudgeRange);
            if (!range.IsEmpty)
            {
                min = converter.FromKg(range.Segments.Min(s => s.Low));
                max = converter.FromKg(range.Segments.Max(s => s.High));
            }
        }

        string? unit = item.OutputAxis switch
        {
            OutputAxis.None => converter.UnitName,
            OutputAxis.Y => converter.UnitName,
            _ => item.Unit
        };

        return new TestItemResult
        {
            ItemName = item.ItemName,
            IsSuccess = item.IsSuccess,
            Error = item.Error,
            Value = value,
            IsOk = pressOk ? item.IsOk : true,
            IsJudged = pressOk && item.IsJudged,
            Level = pressOk ? item.Level : null,
            LevelTextColor = pressOk ? item.LevelTextColor : null,
            LevelBackgroundColor = pressOk ? item.LevelBackgroundColor : null,
            Marker = item.Marker,
            MarkerVisible = item.MarkerVisible,
            MarkerShowLabel = item.MarkerShowLabel,
            MarkerColor = item.MarkerColor,
            MarkerLabelColor = item.MarkerLabelColor,
            MarkerSourceToolId = item.MarkerSourceToolId,
            OutputAxis = item.OutputAxis,
            XValue = item.XValue,
            YValue = yValue,
            XLabel = item.XLabel,
            YLabel = item.YLabel,
            ValueLabel = item.ValueLabel,
            StringValue = item.StringValue,
            SortNumber = item.SortNumber,
            NodeId = item.NodeId,
            IsHidden = item.IsHidden,
            IsCalculatedItem = item.IsCalculatedItem,
            ShouldPersist = item.ShouldPersist,
            Unit = unit,
            MinValue = min,
            MaxValue = max,
            Remark = pressOk ? item.Remark : "压机侧未通过，软件范围判定未启用",
            ElapsedMs = item.ElapsedMs ?? (taskDurationMs > 0 ? taskDurationMs : null)
        };
    }
}
