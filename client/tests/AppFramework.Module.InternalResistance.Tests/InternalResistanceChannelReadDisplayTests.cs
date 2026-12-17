using System.Globalization;
using AppFramework.Module.InternalResistance.Models;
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

    [Fact]
    public void ShowPlaceholders_FiltersEnabledWindowAndSplitsOverFourRows()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            InternalResistanceProfileSection profile = Profile(
                Channel(1, "", "P1", 0.001, 0.002, true),
                Channel(2, "disabled", "", 1, 2, false),
                Channel(3, "CH3", " 2 ", 1.23456, null, true),
                Channel(4, "C4", "", null, null, true),
                Channel(5, "C5", "", 0.5, 0.6, true),
                Channel(6, "C6", "", 0.7, 0.8, true),
                Channel(7, "C7", "", 0.9, 1.0, true),
                Channel(8, "out-of-window", "", null, null, true));
            InternalResistanceSubStationCardViewModel card = new("工位1");

            card.ShowPlaceholders(profile, 1, 7, 3);

            Assert.Equal("--", card.Barcode);
            Assert.Equal("--", card.OverallText);
            Assert.Null(card.IsOk);
            Assert.Equal(new[] { 1, 3, 4, 5, 6, 7 }, card.Readings.Select(r => r.ChannelId));
            Assert.Equal("1(P1)", card.Readings[0].Label);
            Assert.Equal("3(2)", card.Readings[1].Label);
            Assert.Equal("C4", card.Readings[2].Label);
            Assert.Equal("--", card.Readings[0].ValueText);
            Assert.Equal("--", card.Readings[0].ResultText);
            Assert.Equal("0.001", card.Readings[0].LowerLimitText);
            Assert.Equal("0.002", card.Readings[0].UpperLimitText);
            Assert.Equal("1.235", card.Readings[1].LowerLimitText);
            Assert.Equal("-", card.Readings[1].UpperLimitText);
            Assert.Equal(2, card.ReadingColumnCount);
            Assert.Equal(3, card.ReadingColumns[0].Rows.Count);
            Assert.Equal(3, card.ReadingColumns[1].Rows.Count);

            card.ShowPlaceholders(profile, 1, 3, 3);

            Assert.Equal(new[] { 1, 3 }, card.Readings.Select(r => r.ChannelId));
            Assert.Equal(1, card.ReadingColumnCount);
            Assert.Equal(2, card.ReadingColumns[0].Rows.Count);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void ShowPlaceholders_NoProfileClearsRowsButKeepsHeaderColumn()
    {
        InternalResistanceSubStationCardViewModel card = new("工位1");
        card.ShowPlaceholders(Profile(Channel(1, "C1", "", null, null, true)), 1, 8, 3);
        Assert.Single(card.Readings);

        card.ShowPlaceholders(null, 1, 8, 3);

        Assert.Empty(card.Readings);
        Assert.Equal(1, card.ReadingColumnCount);
        Assert.Empty(card.ReadingColumns[0].Rows);
        Assert.Equal("--", card.Barcode);
        Assert.Equal("--", card.OverallText);
        Assert.Null(card.IsOk);
    }

    [Fact]
    public void UpdateResult_WritesBarcodeAndTriStateResult()
    {
        CultureInfo original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            InternalResistanceSubStationCardViewModel card = new("工位1");
            InternalResistanceSubStationResult ok = new(
                "工位1", "SN-1", DateTimeOffset.UnixEpoch, DateTimeOffset.UnixEpoch,
                [new InternalResistanceChannelReading(1, "1(P1)", 0.00123, 0.001, 0.002, true)]);
            card.UpdateResult(ok, 3);
            Assert.Equal("SN-1", card.Barcode);
            Assert.Equal("OK", card.OverallText);
            Assert.True(card.IsOk);
            Assert.Equal("OK", card.Readings[0].ResultText);
            Assert.Equal("0.001", card.Readings[0].ValueText);

            InternalResistanceSubStationResult ng = ok with
            {
                SerialNumber = " ",
                Channels = [new InternalResistanceChannelReading(1, "1(P1)", 0.003, 0.001, 0.002, false)]
            };
            card.UpdateResult(ng, 3);
            Assert.Equal("--", card.Barcode);
            Assert.Equal("NG", card.OverallText);
            Assert.False(card.IsOk);
            Assert.Equal("NG", card.Readings[0].ResultText);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    private static InternalResistanceProfileSection Profile(params InternalResistanceChannelConfig[] channels) => new()
    {
        Channels = [.. channels]
    };

    private static InternalResistanceChannelConfig Channel(
        int id, string label, string detectionPoint, double? lower, double? upper, bool enabled) => new()
    {
        ChannelId = id,
        Label = label,
        DetectionPoint = detectionPoint,
        LowerLimit = lower,
        UpperLimit = upper,
        RangeText = lower is not null && upper is not null
            ? $"[{lower.Value.ToString("R", CultureInfo.InvariantCulture)},{upper.Value.ToString("R", CultureInfo.InvariantCulture)}]"
            : string.Empty,
        Enabled = enabled
    };
}
