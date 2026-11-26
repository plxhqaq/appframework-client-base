using AppFramework.Data.Processing.Models;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Testing;

namespace AppFramework.Module.InternalResistance.Tests;

public sealed class InternalResistanceResultComposerTests
{
    [Fact]
    public void Compose_MapsChannelsWithLimitsAndSidePrefix()
    {
        InternalResistanceSubStationResult result = new(
            "左", "SN1", DateTimeOffset.Now, DateTimeOffset.Now,
            [
                new InternalResistanceChannelReading(1, "CH1", 1.5, 0, 10, true),
                new InternalResistanceChannelReading(2, "CH2", 20, 0, 10, false)
            ]);

        var graph = InternalResistanceResultComposer.Compose(result);

        Assert.False(graph.OverallOk);
        Assert.Equal(2, graph.ItemResults.Count);
        Assert.Equal("左-CH1", graph.ItemResults[0].ItemName);
        Assert.Equal("Ω", graph.ItemResults[0].Unit);
        Assert.Equal(0, graph.ItemResults[0].MinValue);
        Assert.Equal(10, graph.ItemResults[0].MaxValue);
        Assert.True(graph.ItemResults[0].IsJudged);
        Assert.False(graph.ItemResults[1].IsOk);
    }

    [Fact]
    public void Compose_EmptyChannels_IsNg()
    {
        InternalResistanceSubStationResult result = new(
            "左", "SN1", DateTimeOffset.Now, DateTimeOffset.Now, []);

        GraphExecutionResult graph = InternalResistanceResultComposer.Compose(result);

        Assert.False(graph.OverallOk);
        Assert.Empty(graph.ItemResults);
    }

    [Fact]
    public void Compose_PreMeasurementFailure_PreservesOneNgZeroRowPerEnabledChannel()
    {
        InternalResistanceSubStationResult result = new(
            "左", "SN-EARLY", DateTimeOffset.Now, DateTimeOffset.Now,
            [
                new InternalResistanceChannelReading(1, "CH1", 0, 0, 10, false),
                new InternalResistanceChannelReading(2, "CH2", 0, -5, 5, false)
            ],
            Attempts: 0);

        GraphExecutionResult graph = InternalResistanceResultComposer.Compose(result);

        Assert.Equal(0, result.Attempts);
        Assert.False(graph.OverallOk);
        Assert.Equal(2, graph.ItemResults.Count);
        Assert.Equal(new[] { 1, 2 }, graph.ItemResults.Select(item => item.SortNumber));
        Assert.Equal(new[] { "左-CH1", "左-CH2" }, graph.ItemResults.Select(item => item.ItemName));
        Assert.All(graph.ItemResults, item =>
        {
            Assert.Equal(0, item.Value);
            Assert.False(item.IsOk);
            Assert.True(item.IsJudged);
        });
        Assert.Equal(0, graph.ItemResults[0].MinValue);
        Assert.Equal(10, graph.ItemResults[0].MaxValue);
        Assert.Equal(-5, graph.ItemResults[1].MinValue);
        Assert.Equal(5, graph.ItemResults[1].MaxValue);
    }

    [Fact]
    public void Compose_AllOk_IsOk()
    {
        InternalResistanceSubStationResult result = new(
            "右", "SN2", DateTimeOffset.Now, DateTimeOffset.Now,
            [new InternalResistanceChannelReading(9, "CH9", 3, 0, 10, true)]);

        Assert.True(InternalResistanceResultComposer.Compose(result).OverallOk);
    }
}
