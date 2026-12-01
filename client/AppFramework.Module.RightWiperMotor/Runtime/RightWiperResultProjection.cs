using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Runtime;

public static class RightWiperResultProjection
{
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
                Error = result.IsOk is null ? LanguageManager.Instance["RW_Error_Unfinished"] : null,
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
                    : $"范围={result.RangeText};K={setting.CoefficientK};B={setting.CoefficientB}",
            });
            sortNumber++;
        }

        return new GraphExecutionResult
        {
            ItemResults = items,
            OverallOk = snapshot.OverallOk,
            IsEmptyCurve = false,
        };
    }
}
