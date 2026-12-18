using AppFramework.Data.Processing.Models;
using AppFramework.Module.InsulationResistance.Models;

namespace AppFramework.Module.InsulationResistance.Testing;

public static class InsulationResistanceResultComposer
{
    public static GraphExecutionResult Compose(InsulationResistanceRunResult result, InsulationResistanceDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(definition);
        List<TestItemResult> items = [.. result.Readings.Select(reading => new TestItemResult
        {
            ItemName = $"{result.SubStationName}-{reading.Label}",
            Value = reading.Value,
            Unit = InsulationResistanceUnits.Normalize(result.DisplayUnit),
            MinValue = reading.LowerLimit,
            MaxValue = reading.UpperLimit,
            IsOk = reading.IsOk,
            IsJudged = true,
            ShouldPersist = true,
            IsSuccess = result.Outcome != InsulationResistanceOutcome.Invalid
                && reading.Value is double value && double.IsFinite(value)
                && string.IsNullOrWhiteSpace(reading.Error),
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
