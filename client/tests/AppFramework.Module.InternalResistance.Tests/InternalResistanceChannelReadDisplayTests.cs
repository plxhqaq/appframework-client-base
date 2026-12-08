using System.Globalization;
using AppFramework.Module.InternalResistance.UI.ViewModels;

namespace AppFramework.Module.InternalResistance.Tests;

/// <summary>
/// 内阻读数卡显示精度回归：仪表原始精度为 8~9 位小数或科学计数法，
/// 旧的固定 3 位小数会把真实读数截断；显示必须跟随档案「浮点数精度」。
/// </summary>
public sealed class InternalResistanceChannelReadDisplayTests
{
    [Fact]
    public void ValueText_FollowsProfileDecimalPlaces()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

            InternalResistanceChannelReadViewModel raw = new(
                1, "CH1", 0.001234567891, 0.0001, 0.005, true, null);
            // 关闭档案精度：输出原始最短往返文本（不再截断成 0.001）
            Assert.Equal("0.001234567891", raw.ValueText);
            Assert.Equal("0.005", raw.UpperLimitText);

            InternalResistanceChannelReadViewModel nine = raw with { DecimalPlaces = 9 };
            Assert.Equal("0.001234568", nine.ValueText);

            InternalResistanceChannelReadViewModel fifteen = raw with { DecimalPlaces = 15 };
            Assert.Equal("0.001234567891", fifteen.ValueText);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ValueText_TinyValueKeepsScientificNotation()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

            InternalResistanceChannelReadViewModel raw = new(1, "CH1", 1e-9, null, null, true, null);
            Assert.Equal("1E-09", raw.ValueText);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ValueText_MissingValueShowsPlaceholder()
    {
        InternalResistanceChannelReadViewModel empty = new(1, "CH1", null, null, null, false, 9);
        Assert.Equal("--", empty.ValueText);
        Assert.Equal("-", empty.LowerLimitText);
        Assert.Equal("-", empty.UpperLimitText);
    }
}
