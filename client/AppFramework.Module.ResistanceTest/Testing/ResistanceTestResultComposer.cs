using AppFramework.Data.Processing.Models;
using AppFramework.Module.ResistanceTest.Models;

namespace AppFramework.Module.ResistanceTest.Testing;

public static class ResistanceTestResultComposer
{
    public static GraphExecutionResult Compose(ResistanceTestRunResult result, ResistanceTestDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(definition);
        List<TestItemResult> items = [.. result.Readings.Select(reading => new TestItemResult
        {
            ItemName = $"{result.SubStationName}-{reading.Label}",
            Value = reading.Value,
            Unit = definition.Unit,
            MinValue = reading.LowerLimit,
            MaxValue = reading.UpperLimit,
            IsOk = reading.IsOk,
            IsJudged = true,
            IsSuccess = true,
            Error = reading.Error,
            SortNumber = reading.ChannelId,
            NodeId = $"RT_{definition.ModuleId}_{result.SubStationName}_CH{reading.ChannelId}"
        })];
        return new GraphExecutionResult
        {
            ItemResults = items,
            OverallOk = result.IsOk && items.Count > 0 && items.All(i => i.IsOk)
        };
    }
}
