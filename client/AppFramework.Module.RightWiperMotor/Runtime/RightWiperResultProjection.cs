using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Runtime;

public static class RightWiperResultProjection
{
    public const string RotationDirectionItemName = "旋向判定";
    public const string TakebackHallItemName = "霍尔判定";

    public static GraphExecutionResult ToExecutionResult(
        RightWiperTestSnapshot snapshot,
        RightWiperProfileSection profile)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(profile);

        Dictionary<string, RightWiperNumericTestResult> numericResults = snapshot.NumericResults
            .ToDictionary(result => result.TestName, StringComparer.Ordinal);
        List<TestItemResult> items = [];
        int sortNumber = 1;
        foreach (RightWiperNumericItemSetting setting in profile.GetNumericItems())
        {
            RightWiperNumericTestResult result = numericResults.TryGetValue(setting.TestName, out RightWiperNumericTestResult? existing)
                ? existing
                : RightWiperNumericTestResult.Unfinished(setting.TestName, setting.Unit, setting.RangeText);
            RangeCollection ranges = RangeCollection.Parse(result.RangeText);
            RangeSegment? segment = ranges.Segments.Count == 1 ? ranges.Segments[0] : null;
            items.Add(new TestItemResult
            {
                ItemName = result.TestName,
                IsSuccess = result.IsOk == true,
                Error = result.IsOk is null ? "未完成" : null,
                Value = result.Value,
                IsOk = result.IsOk ?? true,
                IsJudged = result.IsOk.HasValue,
                StringValue = result.IsOk is null ? null : result.Value?.ToString("G"),
                SortNumber = sortNumber,
                NodeId = $"right-wiper-{sortNumber}",
                ShouldPersist = true,
                Unit = result.Unit,
                MinValue = segment?.Low,
                MaxValue = segment?.High,
                Remark = result.IsOk is null
                    ? null
                    : $"范围={result.RangeText};K={setting?.CoefficientK ?? 1};B={setting?.CoefficientB ?? 0}",
            });
            sortNumber++;
        }

        items.Add(BooleanItem(RotationDirectionItemName, snapshot.RotationDirectionPassed, sortNumber++));
        items.Add(BooleanItem(TakebackHallItemName, snapshot.TakebackHallPassed, sortNumber++));

        return new GraphExecutionResult
        {
            ItemResults = items,
            OverallOk = snapshot.OverallOk,
            IsEmptyCurve = false,
        };
    }

    private static TestItemResult BooleanItem(string name, bool? value, int sortNumber) => new()
    {
        ItemName = name,
        IsSuccess = value == true,
        Error = value is null ? "未完成" : null,
        Value = null,
        StringValue = value?.ToString().ToLowerInvariant(),
        IsOk = value ?? true,
        IsJudged = value.HasValue,
        SortNumber = sortNumber,
        NodeId = $"right-wiper-{sortNumber}",
        ShouldPersist = true,
    };
}
