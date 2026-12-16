using AppFramework.Data.Processing.Models;
using AppFramework.Module.Capacitance.Models;

namespace AppFramework.Module.Capacitance.Testing;

public static class CapacitanceResultComposer
{
    public static GraphExecutionResult Compose(CapacitanceRunResult result, CapacitanceDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(definition);
        List<TestItemResult> items = [.. result.Readings.Select(reading => new TestItemResult
        {
            ItemName = $"{result.SubStationName}-{reading.Label}",
            Value = reading.Value,
            Unit = reading.Unit ?? definition.Unit,
            MinValue = reading.LowerLimit,
            MaxValue = reading.UpperLimit,
            IsOk = reading.IsOk,
            IsJudged = true,
            IsSuccess = result.SafetyConfirmed
                && result.Outcome != CapacitanceOutcome.Invalid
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
