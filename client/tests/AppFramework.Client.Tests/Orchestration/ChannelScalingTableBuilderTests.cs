using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Orchestration.Stations;

namespace AppFramework.Client.Tests.Orchestration;

/// <summary>
/// 通道换算表派生器 <see cref="ChannelScalingTableBuilder"/> 的纯逻辑护栏（G5-4 拆分自
/// <see cref="StationOrchestrator.ApplyChannelScaling"/> 的派生循环，internal 经 InternalsVisibleTo 开放）。
///
/// 拆分把「去重/冲突告警/条目组装」从「配置取值 + 落库」中剥离：取值回调由调用方注入，故派生规则本身可脱机钉住。
/// 用例固化拆分前语义——条目顺序、逐 (工位,通道) 取值、同一「采集器+通道」跨工位重复时两条都产出（后者经
/// <c>ReplaceAll</c> 覆盖先前，与拆分前一致），防止搬移过程悄悄丢条目或改变取值键。
/// </summary>
public sealed class ChannelScalingTableBuilderTests
{
    [Fact]
    public void Build_EmptyInputReturnsEmpty()
    {
        var builder = new ChannelScalingTableBuilder();

        List<ChannelScalingEntry> entries = builder.Build([], (_, _) => (1.0, 0.0));

        Assert.Empty(entries);
    }

    [Fact]
    public void Build_PreservesStationAndChannelOrderAndResolvesPerChannel()
    {
        var builder = new ChannelScalingTableBuilder();
        StationCollectorBinding b1 = new("C1", "FY072", ["Encoder", "Weight"]);
        StationCollectorBinding b2 = new("C2", "FY072", ["Encoder"]);

        List<(string Station, string Channel)> resolved = [];
        List<ChannelScalingEntry> entries = builder.Build(
            [("S1", b1), ("S2", b2)],
            (station, channel) =>
            {
                resolved.Add((station, channel));
                return station == "S1" ? (2.0, 0.1) : (3.0, 0.2);
            });

        // 条目顺序＝工位顺序×通道顺序；取值键＝(工位名, 通道 Id)
        Assert.Equal(3, entries.Count);
        Assert.Equal("C1", entries[0].CollectorName);
        Assert.Equal("Encoder", entries[0].ChannelId);
        Assert.Equal(2.0, entries[0].Scale);
        Assert.Equal(0.1, entries[0].Zero);
        Assert.Equal(("C2", "Encoder", 3.0, 0.2),
            (entries[2].CollectorName, entries[2].ChannelId, entries[2].Scale, entries[2].Zero));
        Assert.Equal([("S1", "Encoder"), ("S1", "Weight"), ("S2", "Encoder")], resolved);
    }

    [Fact]
    public void Build_SameCollectorChannelAcrossStations_EmitsBothEntriesWithOwnStationValues()
    {
        var builder = new ChannelScalingTableBuilder();
        // 两个工位映射同一「采集器+通道」：后者覆盖先前，两条均产出（覆盖由 ReplaceAll 语义承担）
        StationCollectorBinding shared = new("C1", "FY072", ["Encoder"]);

        List<ChannelScalingEntry> entries = builder.Build(
            [("S1", shared), ("S2", shared)],
            (station, _) => station == "S1" ? (1.0, 0.0) : (9.0, 8.0));

        Assert.Equal(2, entries.Count);
        Assert.Equal(1.0, entries[0].Scale);
        Assert.Equal(9.0, entries[1].Scale);
    }

    [Fact]
    public void Build_ChannelDedupKeyIsCaseInsensitiveAcrossCollectorName()
    {
        var builder = new ChannelScalingTableBuilder();
        // 采集器名仅大小写不同、通道相同：仍视为同一「采集器+通道」（HashSet OrdinalIgnoreCase）
        StationCollectorBinding a = new("c1", "FY072", ["Encoder"]);
        StationCollectorBinding b = new("C1", "FY072", ["Encoder"]);

        int resolveCount = 0;
        List<ChannelScalingEntry> entries = builder.Build(
            [("S1", a), ("S2", b)],
            (_, _) => { resolveCount++; return (1.0, 0.0); });

        // 去重仅影响告警，不影响条目产出：两条都保留、取值各一次
        Assert.Equal(2, entries.Count);
        Assert.Equal(2, resolveCount);
    }
}
