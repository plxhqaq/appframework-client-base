// ============================================================================
//  文件：ServoPressRunMetadata.cs
//  说明：压机运行元数据（写入持久化载荷的 JSON 字符串，供存盘贡献生成 运行数据.json /
//        压装步序.csv；不随数据链输出项混入判定列表）。
// ============================================================================

using System.Globalization;
using System.Text.Json;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;

namespace AppFramework.Module.ServoPress.Models;

public static class ServoPressRunMetadata
{
    public const string EntryName = "压机运行数据";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static string BuildJson(
        ServoPressProfileSection? profile,
        ServoPressStationSection station,
        ServoPressSnapshot snapshot,
        ServoPressEvaluation evaluation,
        IReadOnlyList<ServoPressStepSample> stepSamples,
        string? serialNumber,
        string archiveName,
        DateTime startedAt,
        DateTime finishedAt,
        int curvePointCount,
        string? operatorName = null)
    {
        ServoPressUnitConverter converter = station.UnitConverter;
        List<object> steps = [];
        foreach (ServoPressStep step in profile?.OrderedSteps ?? [])
        {
            ServoPressStepSample? sample = stepSamples.FirstOrDefault(s => s.StepNumber == step.StepSortNumber);
            double? endPos = sample?.EndPositionMm;
            double? endPressKg = sample?.EndPressureKg;
            double? maxPressKg = sample?.MaxPressureKg;
            if (snapshot.ResultBlockFresh && step.StepSortNumber == snapshot.CurrentStep)
            {
                endPos ??= snapshot.StepEndPositionMm;
                endPressKg ??= snapshot.StepEndPressureKg;
                maxPressKg ??= snapshot.StepMaxPressureKg;
            }
            steps.Add(new
            {
                stepNumber = step.StepSortNumber,
                name = step.EnsureName(step.StepSortNumber),
                instructionMode = step.StepInstructioMode,
                triggerCondition = step.StepTriggerConditions,
                completionCondition = step.StepCompletionConditions,
                endPositionMm = endPos,
                endPressureKg = endPressKg,
                maxPressureKg = maxPressKg,
                peakTorquePercent = snapshot.ResultBlockFresh && step.StepSortNumber == snapshot.CurrentStep ? (double?)snapshot.StepPeakTorquePercent : null,
                elapsedMs = sample?.ElapsedMs,
                positionMinMm = step.StepPositiosMin / 100.0,
                positionMaxMm = step.StepPositiosMax / 100.0,
                pressureMinKg = step.StepPressureMin,
                pressureMaxKg = step.StepPressureMax
            });
        }

        object payload = new
        {
            schemaVersion = 1,
            moduleId = ServoPressContext.ModuleIdValue,
            archiveName,
            archiveVersion = profile is null ? (int?)null : null,
            serialNumber = serialNumber ?? string.Empty,
            operatorName = operatorName ?? string.Empty,
            startedAt,
            finishedAt,
            triggerMode = station.TriggerMode.ToString(),
            triggerLogic = station.TriggerLogic.ToString(),
            serialValidation = new
            {
                required = station.RequireSerialNumberBeforeStart,
                passed = !string.IsNullOrWhiteSpace(serialNumber)
            },
            unit = new { display = converter.UnitName, factor = converter.FactorFromKg, @base = "kg" },
            press = new
            {
                result = evaluation.PressResult.ToString(),
                stateCode = snapshot.State,
                ngCode = evaluation.NgCode,
                reason = evaluation.PressReason,
                faultCodes = snapshot.HistoryFaultCodes,
                peakTorquePercent = evaluation.PeakTorquePercent,
                maxPressureKg = evaluation.MaxPressureKg,
                finalPressureKg = evaluation.FinalPressureKg,
                endPositionMm = snapshot.EndPositionMm,
                maxPositionMm = snapshot.MaxPositionMm,
                taskDurationMs = evaluation.TaskDurationMs,
                stableValuesFromRegisters = evaluation.StableValuesFromPressRegisters
            },
            software = new
            {
                applied = evaluation.SoftwareJudgmentApplied,
                overallOk = evaluation.ExecutionResult.OverallOk,
                judgeSource = evaluation.JudgeSource,
                items = evaluation.ExecutionResult.ItemResults.Select(i => new
                {
                    name = i.ItemName,
                    value = i.Value,
                    stringValue = i.StringValue,
                    unit = i.Unit,
                    min = i.MinValue,
                    max = i.MaxValue,
                    isJudged = i.IsJudged,
                    isOk = i.IsOk,
                    level = i.Level,
                    remark = i.Remark
                }).ToArray()
            },
            steps,
            curve = new
            {
                file = $"曲线数据/{ServoPressResultEvaluator.CurveSourceName}.csv",
                sampleCount = curvePointCount,
                sampleRateHz = station.CurveSampleRateHz,
                xUnit = "mm",
                yUnit = converter.UnitName
            }
        };

        return JsonSerializer.Serialize(payload, JsonOptions);
    }

    /// <summary>从元数据 JSON 提取压装步序 CSV 内容。</summary>
    public static string? BuildStepsCsvFromMetadata(string metadataJson, string unitName)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(metadataJson);
            if (!doc.RootElement.TryGetProperty("steps", out JsonElement steps) || steps.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            ServoPressUnitConverter converter = ServoPressUnitContext.Current;
            List<string> lines =
            [
                "步序,名称,指令模式,触发条件,结束位置(mm),结束压力(" + unitName + "),最大压力(" + unitName + "),耗时(ms),位置下限(mm),位置上限(mm),压力下限(" + unitName + "),压力上限(" + unitName + ")"
            ];
            foreach (JsonElement s in steps.EnumerateArray())
            {
                string num(string prop)
                {
                    if (!s.TryGetProperty(prop, out JsonElement v) || v.ValueKind == JsonValueKind.Null) return string.Empty;
                    return v.ValueKind == JsonValueKind.Number ? v.GetDouble().ToString("G", CultureInfo.InvariantCulture) : v.ToString();
                }
                string pressConv(string prop)
                {
                    if (!s.TryGetProperty(prop, out JsonElement v) || v.ValueKind != JsonValueKind.Number) return string.Empty;
                    return converter.FormatFromKg(v.GetDouble());
                }
                lines.Add(string.Join(",", new[]
                {
                    num("stepNumber"), Csv(num("name")), num("instructionMode"), num("triggerCondition"),
                    num("endPositionMm"), pressConv("endPressureKg"), pressConv("maxPressureKg"),
                    num("elapsedMs"), num("positionMinMm"), num("positionMaxMm"),
                    pressConv("pressureMinKg"), pressConv("pressureMaxKg")
                }));
            }
            return string.Join("\r\n", lines) + "\r\n";
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string Csv(string value) =>
        value.IndexOfAny([',', '"', '\r', '\n']) >= 0 ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
}
