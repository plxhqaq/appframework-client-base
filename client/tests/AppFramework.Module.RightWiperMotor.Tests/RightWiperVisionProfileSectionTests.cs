using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperVisionProfileSectionTests
{
    [Fact]
    public void DefaultOrder_MatchesProtocolSequence()
    {
        RightWiperVisionProfileSection section = new();

        Assert.Equal(RightWiperVisionProfileSection.NumericItemKeys, section.GetNumericItemOrder());
        Assert.Equal(section.GetNumericItems(), section.GetOrderedNumericItems());
    }

    [Fact]
    public void NumericItemOrder_FillsMissingAndDropsUnknownOrDuplicateKeys()
    {
        RightWiperVisionProfileSection section = new()
        {
            NumericItemOrder =
            [
                nameof(RightWiperVisionProfileSection.TakebackCurrent),
                "Unknown",
                nameof(RightWiperVisionProfileSection.TakebackCurrent),
            ],
        };

        IReadOnlyList<string> order = section.GetNumericItemOrder();

        Assert.Equal(9, order.Count);
        Assert.Equal(nameof(RightWiperVisionProfileSection.TakebackCurrent), order[0]);
        Assert.Equal(nameof(RightWiperVisionProfileSection.StaticCurrent), order[1]);
        Assert.DoesNotContain("Unknown", order);
        Assert.Equal(order.Count, order.Distinct().Count());
        Assert.Equal(
            order.Select(section.GetNumericItem),
            section.GetOrderedNumericItems());
    }
}
