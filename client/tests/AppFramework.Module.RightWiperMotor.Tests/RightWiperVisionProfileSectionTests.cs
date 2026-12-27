using AppFramework.Core.Internationalization;
using AppFramework.Module.RightWiperMotor.Models;

namespace AppFramework.Module.RightWiperMotor.Tests;

public sealed class RightWiperVisionProfileSectionTests
{
    [Fact]
    public void Defaults_PlcReadyTimeoutAndAttemptsMatchLegacyBehavior()
    {
        RightWiperProfileSection height = new();
        RightWiperVisionProfileSection vision = new();

        Assert.Equal(15d, height.PlcReadyTimeoutSeconds);
        Assert.Equal(2, height.PlcReadyMaxAttempts);
        Assert.Equal(15d, vision.PlcReadyTimeoutSeconds);
        Assert.Equal(2, vision.PlcReadyMaxAttempts);
    }

    [Fact]
    public void Validate_RejectsNonPositivePlcReadyTimeoutAndAttempts()
    {
        RightWiperProfileSection height = new()
        {
            PlcReadyTimeoutSeconds = 0,
            PlcReadyMaxAttempts = 0,
        };
        RightWiperVisionProfileSection vision = new()
        {
            PlcReadyTimeoutSeconds = 0,
            PlcReadyMaxAttempts = 0,
        };

        foreach (IReadOnlyList<string> errors in new[] { height.Validate(), vision.Validate() })
        {
            Assert.Contains(LanguageManager.Instance["RW_Validation_PlcReadyTimeout"], errors);
            Assert.Contains(LanguageManager.Instance["RW_Validation_PlcReadyAttempts"], errors);
        }
    }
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
