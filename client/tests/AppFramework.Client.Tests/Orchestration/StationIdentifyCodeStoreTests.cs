using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Orchestration.Stations;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// 工位识别码持久化器 <see cref="StationIdentifyCodeStore"/> 的纯逻辑护栏（G5-4 拆分自
/// <see cref="StationOrchestrator"/> 的 <c>EnsureStationIdentifyCodes</c>，internal 经 InternalsVisibleTo 开放）。
///
/// 拆出两段可脱机验证的决策：<see cref="StationIdentifyCodeStore.NeedsGeneration"/>（快速路径：齐全则不回写）与
/// <see cref="StationIdentifyCodeStore.PopulateMissing"/>（补齐工位 + 仅对空白识别码生成）。用例钉住
/// 「缺项/空白才生成、已有值不被覆盖、补齐命名 StationN、超出数量项不参与判定」，防止搬移改变回写触发条件。
/// </summary>
public sealed class StationIdentifyCodeStoreTests
{
    // ---- NeedsGeneration ----

    [Fact]
    public void NeedsGeneration_NullStations_ReturnsTrue()
        => Assert.True(StationIdentifyCodeStore.NeedsGeneration(null, 1));

    [Fact]
    public void NeedsGeneration_FewerStationsThanCount_ReturnsTrue()
        => Assert.True(StationIdentifyCodeStore.NeedsGeneration(
            [new() { StationIdentifyCode = ">!`x`!<" }], 2));

    [Fact]
    public void NeedsGeneration_BlankCodeAmongRange_ReturnsTrue()
        => Assert.True(StationIdentifyCodeStore.NeedsGeneration(
            [new() { StationIdentifyCode = ">!`a`!<" }, new() { StationIdentifyCode = "  " }], 2));

    [Fact]
    public void NeedsGeneration_AllPresentWithinCount_ReturnsFalse()
    {
        List<StationHardwareConfig> stations =
        [
            new() { StationIdentifyCode = ">!`a`!<" },
            new() { StationIdentifyCode = ">!`b`!<" },
            new() { StationIdentifyCode = ">!`c`!<" },  // 超出 stationCount 的第三项不参与判定
        ];
        Assert.False(StationIdentifyCodeStore.NeedsGeneration(stations, 2));
    }

    [Fact]
    public void NeedsGeneration_ZeroCount_ReturnsFalse()
        => Assert.False(StationIdentifyCodeStore.NeedsGeneration(null, 0));

    // ---- PopulateMissing ----

    [Fact]
    public void PopulateMissing_PadsToCountWithIndexedDefaultNames()
    {
        List<StationHardwareConfig> stations = [new() { StationName = "S1", StationIdentifyCode = ">!`a`!<" }];
        int seq = 0;
        StationIdentifyCodeStore.PopulateMissing(stations, 3, () => $">!`gen{++seq}`!<");

        Assert.Equal(3, stations.Count);
        Assert.Equal("Station2", stations[1].StationName);
        Assert.Equal("Station3", stations[2].StationName);
    }

    [Fact]
    public void PopulateMissing_GeneratesOnlyForBlankKeepsExisting()
    {
        List<StationHardwareConfig> stations =
        [
            new() { StationName = "S1", StationIdentifyCode = ">!`keep`!<" },
            new() { StationName = "S2", StationIdentifyCode = "" },
            new() { StationName = "S3", StationIdentifyCode = "   " },
        ];
        int seq = 0;
        StationIdentifyCodeStore.PopulateMissing(stations, 3, () => $">!`gen{++seq}`!<");

        // 已有值原样保留；空白项按注入工厂生成（可确定性验证）
        Assert.Equal(">!`keep`!<", stations[0].StationIdentifyCode);
        Assert.Equal(">!`gen1`!<", stations[1].StationIdentifyCode);
        Assert.Equal(">!`gen2`!<", stations[2].StationIdentifyCode);
        Assert.Equal(2, seq);
    }

    [Fact]
    public void PopulateMissing_NewPaddedStationsAlsoGetGeneratedCode()
    {
        List<StationHardwareConfig> stations = [];
        StationIdentifyCodeStore.PopulateMissing(stations, 2, () => ">!`new`!<");

        Assert.Equal(2, stations.Count);
        Assert.All(stations, s => Assert.Equal(">!`new`!<", s.StationIdentifyCode));
    }

    [Fact]
    public void PopulateMissing_ExtraStationsBeyondCountUntouched()
    {
        // 仅处理前 stationCount 个；超出部分既不裁剪也不生成
        List<StationHardwareConfig> stations =
        [
            new() { StationIdentifyCode = "" },
            new() { StationIdentifyCode = "" },
        ];
        StationIdentifyCodeStore.PopulateMissing(stations, 1, () => ">!`x`!<");

        Assert.Equal(">!`x`!<", stations[0].StationIdentifyCode);
        Assert.Equal("", stations[1].StationIdentifyCode);
    }
}
