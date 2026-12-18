using AppFramework.Data.Processing.Models;
using AppFramework.Module.InternalResistance.Models;

namespace AppFramework.Module.InternalResistance.Testing;

/// <summary>子站结果 → 数据链结果（每通道一项，名称带子站前缀）。</summary>
public static class InternalResistanceResultComposer
{
    public static GraphExecutionResult Compose(InternalResistanceSubStationResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        string unit = InternalResistanceUnits.Normalize(result.DisplayUnit);
        List<TestItemResult> items =
        [
            .. result.Channels.Select(channel => new TestItemResult
            {
                ItemName = $"{result.SubStationName}-{channel.Label}",
                Value = channel.Value,
                Unit = unit,
                MinValue = channel.LowerLimit,
                MaxValue = channel.UpperLimit,
                IsOk = channel.IsOk,
                IsJudged = true,
                IsSuccess = true,
                ShouldPersist = true,
                SortNumber = channel.ChannelId,
                NodeId = $"IR_{result.SubStationName}_CH{channel.ChannelId}"
            })
        ];

        return new GraphExecutionResult
        {
            ItemResults = items,
            OverallOk = result.IsOk && items.Count > 0 && items.All(item => item.IsOk)
        };
    }
}
