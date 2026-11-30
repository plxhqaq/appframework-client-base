using AppFramework.ViewModels.Home;

namespace AppFramework.Client.Tests;

public sealed class StationResultDisplayTests
{
    [Fact]
    public void ValueText_PrefersNumericFormattingOverRawStringValue()
    {
        TestItemResultViewModel item = new()
        {
            Value = 1.25,
            StringValue = "1.25",
            ValueLabel = "值",
        };

        Assert.Equal("值: 1.250", item.ValueText);
    }

    [Fact]
    public void ValueText_ShowsBooleanStringWhenNoNumericValueExists()
    {
        TestItemResultViewModel item = new()
        {
            StringValue = "true",
        };

        Assert.Equal("true", item.ValueText);
    }
}
