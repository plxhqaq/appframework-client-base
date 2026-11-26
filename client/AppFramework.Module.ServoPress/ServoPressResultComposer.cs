// ============================================================================
//  文件：ServoPressResultComposer.cs
//  说明：伺服压机结果合成器（纯函数，无状态）。
//        把「档案步序 + 逐步采样切片 + 曲线原始点」合成为数据链统一的 GraphExecutionResult：
//        每个已执行步产出两个测试项（当前步的时序与判定都在 PLC 侧完成，上位机只做记录与判定复核）：
//          · {步序名}_Pressure      = 该步最大压力（判定=StepPressureMin..Max）
//          · {步序名}_Displacement  = 该步结束位置 mm（判定=StepPositiosMin..Max / 1000）
//        X 通道统一携带该步结束位置（XLabel="位置(mm)"），详细 CSV/XLSX 的角度列自动带出。
//        未观测到的步（轮询快于步序跳变而未捕获）：IsJudged=false、IsOk=true、
//        Error="未观测到该步"，不把总结果拖 NG（总结果以 PLC 的 OK/NG 信号为准）。
//        曲线原始点通过 PersistenceRequests（Kind=Curve）随结果落库（图不入库，可变现重建）。
// ============================================================================

using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress;

/// <summary>
/// 伺服压机结果合成器：逐步切片 → 数据链执行结果（每步两项 + 总结果 + 曲线持久化请求）。
/// </summary>
public static class ServoPressResultComposer
{
    /// <summary>压力测试项后缀（上传 param_key 形如「预压_Pressure」）</summary>
    public const string PressureSuffix = "_Pressure";

    /// <summary>位移测试项后缀</summary>
    public const string DisplacementSuffix = "_Displacement";

    /// <summary>位移字段标签</summary>
    public const string DisplacementLabel = "位置(mm)";

    /// <summary>压力字段标签前缀（单位动态拼接）</summary>
    public const string PressureLabelPrefix = "压力";

    /// <summary>曲线承载节点 Id（持久化请求用，稳定常量便于历史记录回溯）</summary>
    public const string CurveNodeId = "ServoPressCurve";

    /// <summary>曲线承载节点名</summary>
    public const string CurveNodeName = "压力-位移曲线";

    /// <summary>曲线来源名（CSV 文件名/预览页签用）</summary>
    public const string CurveSourceName = "压力-位移";

    /// <summary>
    /// 合成测试结果。
    /// </summary>
    /// <param name="profile">档案段（步序定义；null = 无档案，按已观测步合成）</param>
    /// <param name="samples">逐步切片（采样器产出，按出现顺序）</param>
    /// <param name="curve">曲线原始点（X = 位置 mm，Y = 压力）</param>
    /// <param name="station">工位设备级设置段（压力单位/小数位）</param>
    /// <param name="plcNg">PLC 侧总结果是否 NG（1382 置位或 5377 == 30）</param>
    public static GraphExecutionResult Compose(
        ServoPressProfileSection? profile,
        IReadOnlyList<ServoPressStepSample> samples,
        (double[] X, double[] Y) curve,
        ServoPressStationSection station,
        bool plcNg)
    {
        ArgumentNullException.ThrowIfNull(samples);
        ArgumentNullException.ThrowIfNull(station);

        string unit = station.PressureUnit.ToUnitText();
        string pressureLabel = $"{PressureLabelPrefix}({unit})";
        Dictionary<int, ServoPressStepSample> observed = [];
        foreach (ServoPressStepSample sample in samples)
        {
            observed[sample.StepNumber] = sample;
        }

        // 期望步序：档案声明的活动步；无档案时按已观测步（保持记录不丢）
        List<(int Number, string Name, ServoPressStep? Definition)> expected = [];
        if (profile is not null && profile.ActiveSteps.Count > 0)
        {
            foreach (ServoPressStep step in profile.ActiveSteps)
            {
                expected.Add((step.StepSortNumber, step.EnsureName(step.StepSortNumber), step));
            }
        }
        else
        {
            foreach (ServoPressStepSample sample in samples)
            {
                expected.Add((sample.StepNumber, $"步序{sample.StepNumber}", null));
            }
        }

        List<TestItemResult> items = [];
        string missingText = LanguageManager.Instance["SP_Err_StepNotObserved"];
        int sortNumber = 0;

        foreach ((int number, string name, ServoPressStep? definition) in expected)
        {
            bool hasSample = observed.TryGetValue(number, out ServoPressStepSample? sample);
            double maxPressure = hasSample ? sample!.MaxPressure : 0;
            double endPositionMm = hasSample ? sample!.EndPositionMm : 0;
            double elapsedMs = hasSample ? sample!.ElapsedMs : 0;

            bool pressureJudged = definition?.HasPressureJudge == true;
            bool positionJudged = definition?.HasPositionJudge == true;
            double pressureMin = definition?.StepPressureMin ?? 0;
            double pressureMax = definition?.StepPressureMax ?? 0;
            double positionMin = (definition?.StepPositiosMin ?? 0) / 1000.0;
            double positionMax = (definition?.StepPositiosMax ?? 0) / 1000.0;

            items.Add(new TestItemResult
            {
                ItemName = name + PressureSuffix,
                NodeId = $"ServoPressStep{number}",
                SortNumber = ++sortNumber,
                Value = hasSample ? maxPressure : null,
                ValueLabel = pressureLabel,
                Unit = unit,
                MinValue = pressureJudged ? pressureMin : null,
                MaxValue = pressureJudged ? pressureMax : null,
                Remark = name,
                ElapsedMs = hasSample ? elapsedMs : null,
                XValue = hasSample ? endPositionMm : null,
                XLabel = DisplacementLabel,
                OutputAxis = OutputAxis.X,
                IsSuccess = hasSample,
                Error = hasSample ? null : missingText,
                IsJudged = hasSample && pressureJudged,
                IsOk = hasSample
                    ? (!pressureJudged || (maxPressure >= pressureMin && maxPressure <= pressureMax)) && !plcNg
                    : !plcNg,
                ShouldPersist = true,
            });

            items.Add(new TestItemResult
            {
                ItemName = name + DisplacementSuffix,
                NodeId = $"ServoPressStep{number}",
                SortNumber = ++sortNumber,
                Value = hasSample ? endPositionMm : null,
                ValueLabel = DisplacementLabel,
                Unit = "mm",
                MinValue = positionJudged ? positionMin : null,
                MaxValue = positionJudged ? positionMax : null,
                Remark = name,
                ElapsedMs = hasSample ? elapsedMs : null,
                XValue = hasSample ? endPositionMm : null,
                XLabel = DisplacementLabel,
                OutputAxis = OutputAxis.X,
                IsSuccess = hasSample,
                Error = hasSample ? null : missingText,
                IsJudged = hasSample && positionJudged,
                IsOk = hasSample
                    ? (!positionJudged || (endPositionMm >= positionMin && endPositionMm <= positionMax)) && !plcNg
                    : !plcNg,
                ShouldPersist = true,
            });
        }

        // 总结果：PLC 结论与各判定项之与（未观测步不参与，避免「漏采样」被误判产品 NG）
        bool overallOk = !plcNg && items.Where(item => item.IsJudged).All(item => item.IsOk);

        List<PersistenceRequest> persistence =
        [
            new PersistenceRequest
            {
                NodeId = CurveNodeId,
                NodeName = CurveNodeName,
                SaveScreenshot = false,
                Entries =
                [
                    new PersistenceEntry
                    {
                        SourceName = CurveSourceName,
                        Kind = DataKind.Curve,
                        Curve = new CurveData([.. curve.X], [.. curve.Y]),
                        ExportToXlsx = true,
                    },
                ],
            },
        ];

        return new GraphExecutionResult
        {
            ItemResults = items,
            IsEmptyCurve = false,
            OverallOk = overallOk,
            PersistenceRequests = persistence,
        };
    }
}
