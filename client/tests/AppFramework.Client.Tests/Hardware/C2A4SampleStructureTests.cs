// ============================================================================
//  文件：C2A4SampleStructureTests.cs
//  说明：阶段 2（性能优化 B2）——守护 C2A4Sample struct 内联语义：
//        1) 无引用字段（sizeof 恒为 72 字节：6×8 double + 6×4 int）；
//        2) PhysicalAt / RawAt 索引序与 C2A4Channels.All 一致；
//        3) 越界返 0 与原 Extract 判空语义等价；
//        4) 缩放层逐字段线性变换正确、Raw 直通不变。
//
//        为什么值得测：B2 把 Physical/Raw 两个数组字段拆成 12 个值字段，任何
//        "字段顺序错位 / 越界语义漂移 / 缩放通道串位"都会静默导致显示值错误，
//        而编译期与运行时都不会抛。这些断言是护栏，不是重复的字段读写。
// ============================================================================

using System.Reflection;
using System.Runtime.InteropServices;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.Models;
using AppFramework.Hardware.DataAcquisition.C2A4.Plugins;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Client.Tests.Hardware;

public sealed class C2A4SampleStructureTests
{
    [Fact]
    public void C2A4Sample_IsValueType_HasNoReferenceFields()
    {
        // struct 且字段全为值类型：这是 GC 分配优化的核心不变式（阶段 2 B2）
        Assert.True(typeof(C2A4Sample).IsValueType);
        foreach (FieldInfo f in typeof(C2A4Sample).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public))
        {
            Assert.False(f.FieldType.IsValueType == false,
                $"C2A4Sample 出现引用类型字段 {f.Name}:{f.FieldType}，破坏 B2 的分配消除前置条件");
        }
    }

    [Fact]
    public void C2A4Sample_SizeIs72Bytes()
    {
        // 6 double + 6 int = 48 + 24 = 72；数组 20000 元素约 1.4MB 属 LOH（B4 处理）
        Assert.Equal(72, Marshal.SizeOf<C2A4Sample>());
    }

    [Fact]
    public void PhysicalAt_MatchesFieldOrderOfC2A4ChannelsAll()
    {
        var s = new C2A4Sample { A0 = 0.1, A1 = 0.2, A2 = 0.3, A3 = 0.4, E0 = 0.5, E1 = 0.6 };
        for (int i = 0; i < C2A4Sample.ChannelCount; i++)
        {
            Assert.Equal(0.1 * (i + 1), s.PhysicalAt(i), 6);
        }
    }

    [Fact]
    public void RawAt_MatchesFieldOrderOfC2A4ChannelsAll()
    {
        var s = new C2A4Sample { RawA0 = 100, RawA1 = 200, RawA2 = 300, RawA3 = 400, RawE0 = 500, RawE1 = 600 };
        for (int i = 0; i < C2A4Sample.ChannelCount; i++)
        {
            Assert.Equal((i + 1) * 100, s.RawAt(i));
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public void PhysicalAt_OutOfBounds_ReturnsZero(int index)
    {
        var s = new C2A4Sample { A0 = 1, A1 = 2, A2 = 3, A3 = 4, E0 = 5, E1 = 6 };
        Assert.Equal(0.0, s.PhysicalAt(index));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    [InlineData(int.MaxValue)]
    public void RawAt_OutOfBounds_ReturnsZero(int index)
    {
        var s = new C2A4Sample { RawA0 = 11, RawA1 = 22, RawA2 = 33, RawA3 = 44, RawE0 = 55, RawE1 = 66 };
        Assert.Equal(0, s.RawAt(index));
    }

    [Fact]
    public void ScalingLayer_NonIdentityChannels_ScalePerFieldAndPassRawThrough()
    {
        // 每通道 Scale/Zero 不同：Analog0=2×+10 / Analog1=0.5×+1 / Analog2/3=identity / Encoder0=1×-100 / Encoder1=identity
        var scaling = new Dictionary<(string, string), ChannelScaling>
        {
            [("CollectorA", C2A4Channels.Analog0)] = new(2.0, 10.0),
            [("CollectorA", C2A4Channels.Analog1)] = new(0.5, 1.0),
            [("CollectorA", C2A4Channels.Encoder0)] = new(1.0, -100.0),
        };
        var layer = new C2A4ScalingLayer(new FakeScalingService(scaling));

        var src = new C2A4Sample
        {
            A0 = 1.0,
            A1 = 2.0,
            A2 = 3.0,
            A3 = 4.0,
            E0 = 5.0,
            E1 = 6.0,
            RawA0 = 111,
            RawA1 = 222,
            RawA2 = 333,
            RawA3 = 444,
            RawE0 = 555,
            RawE1 = 666,
        };
        var record = new DataCollectorRecord<C2A4DataFrame>
        {
            Source = "CollectorA",
            Timestamp = 0,
            Data = new C2A4DataFrame { SlaveNo = 1, Samples = [src], Timestamp = DateTime.UtcNow, SampleRateHz = 1000 },
        };

        DataCollectorRecord<C2A4DataFrame> scaled = layer.Apply(record);
        C2A4Sample s = scaled.Data.Samples[0];

        // 换算物理值：
        Assert.Equal(1.0 * 2.0 + 10.0, s.A0, 6);
        Assert.Equal(2.0 * 0.5 + 1.0, s.A1, 6);
        Assert.Equal(3.0, s.A2, 6);          // identity
        Assert.Equal(4.0, s.A3, 6);          // identity
        Assert.Equal(5.0 * 1.0 - 100.0, s.E0, 6);
        Assert.Equal(6.0, s.E1, 6);          // identity

        // Raw 全部直通：
        Assert.Equal(111, s.RawA0);
        Assert.Equal(222, s.RawA1);
        Assert.Equal(333, s.RawA2);
        Assert.Equal(444, s.RawA3);
        Assert.Equal(555, s.RawE0);
        Assert.Equal(666, s.RawE1);
    }

    [Fact]
    public void ScalingLayer_AllIdentity_PassesThroughWithoutAllocation()
    {
        // 缺省换算：Apply 应直接返回原 record 引用，不复制 samples 数组。
        var layer = new C2A4ScalingLayer(new FakeScalingService(new Dictionary<(string, string), ChannelScaling>()));
        var src = new C2A4Sample { A0 = 1, A1 = 2, A2 = 3, A3 = 4, E0 = 5, E1 = 6 };
        var samples = new[] { src };
        var record = new DataCollectorRecord<C2A4DataFrame>
        {
            Source = "X",
            Timestamp = 0,
            Data = new C2A4DataFrame { SlaveNo = 1, Samples = samples, Timestamp = DateTime.UtcNow },
        };

        DataCollectorRecord<C2A4DataFrame> result = layer.Apply(record);

        Assert.Same(record, result);
        Assert.Same(samples, result.Data.Samples);
    }

    [Fact]
    public void ScalingLayer_EmptySamples_ReturnsOriginalRecord()
    {
        var layer = new C2A4ScalingLayer(new FakeScalingService(new Dictionary<(string, string), ChannelScaling>()));
        var record = new DataCollectorRecord<C2A4DataFrame>
        {
            Source = "X",
            Timestamp = 0,
            Data = new C2A4DataFrame { SlaveNo = 1, Samples = [], Timestamp = DateTime.UtcNow },
        };

        Assert.Same(record, layer.Apply(record));
    }

    private sealed class FakeScalingService : IChannelScalingService
    {
        private readonly Dictionary<(string, string), ChannelScaling> _table;
        public FakeScalingService(Dictionary<(string, string), ChannelScaling> table) => _table = table;
        public ChannelScaling Get(string collectorName, string channelId) =>
            _table.TryGetValue((collectorName, channelId), out ChannelScaling s) ? s : new ChannelScaling(1.0, 0.0);
        public void ReplaceAll(IEnumerable<ChannelScalingEntry> entries) { /* 本测试未用 */ }
    }
}
