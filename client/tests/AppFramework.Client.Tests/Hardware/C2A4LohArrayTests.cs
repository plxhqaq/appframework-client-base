// ============================================================================
//  文件：C2A4LohArrayTests.cs
//  说明：阶段 2（性能优化 B4）——守护大帧走 GC.AllocateUninitializedArray 后的语义不变式：
//        "跳过 zero-init 但每个字段都被完整写入"，即读到的每个采样点都是有效业务值，
//        不存在因未初始化导致的字段读残留。
//
//        为什么值得测：B4 只在 hot loop 会 100% 覆盖所有字段时才安全。任何"某字段忘了写"
//        或"循环提前 break/continue"都会静默读到堆内存残影（新分配可能含上一代数据），
//        在测试机不一定复现、在生产上极难定位。三档阈值覆盖（小/边界/大）确保两条分配
//        路径都有断言。
//
//        为什么不断言"分配字节下降"：AllocateUninitializedArray 与 new T[] 分配的字节数一致，
//        只是跳过 memset——GetAllocatedBytesForCurrentThread 测不出差；time-based 断言在
//        CI 抖动大，不宜写死。故本文件只做**正确性护栏**；性能收益交给冒烟 + dotnet-counters
//        在阶段 2 收尾汇总里给数据。
// ============================================================================

using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.Models;
using AppFramework.Hardware.DataAcquisition.C2A4.Plugins;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Client.Tests.Hardware;

public sealed class C2A4LohArrayTests
{
    // 阈值 1000 与 ScalingLayer.LohUninitializedThreshold / Collector.LohUninitializedThreshold 对齐。
    // 三档覆盖：<1000（new[]）/ ==1000（AllocateUninitializedArray 起点）/ >1000 显著大（LOH 明确路径）。
    private const int SmallBatch = 999;
    private const int BoundaryBatch = 1000;
    private const int LargeBatch = 2000;

    [Theory]
    [InlineData(SmallBatch)]
    [InlineData(BoundaryBatch)]
    [InlineData(LargeBatch)]
    public void Apply_AcrossAllocationThresholds_EveryFieldIsInitialized(int sampleCount)
    {
        // 每通道非恒等换算：Scale=2 / Zero=1，Raw 应直通。
        // 若某字段被"忘记写"（ AllocateUninitializedArray 未覆盖到的 index/field 组合 ），
        // 会读到堆残影——本用例断言每一个 i、每一个 c 都严格匹配业务公式，杜绝这种静默漂移。
        var scaling = new Dictionary<(string, string), ChannelScaling>
        {
            [("CollectorA", C2A4Channels.Analog0)] = new(2.0, 1.0),
            [("CollectorA", C2A4Channels.Analog1)] = new(2.0, 1.0),
            [("CollectorA", C2A4Channels.Analog2)] = new(2.0, 1.0),
            [("CollectorA", C2A4Channels.Analog3)] = new(2.0, 1.0),
            [("CollectorA", C2A4Channels.Encoder0)] = new(2.0, 1.0),
            [("CollectorA", C2A4Channels.Encoder1)] = new(2.0, 1.0),
        };
        var layer = new C2A4ScalingLayer(new FakeScalingService(scaling));

        // 构造可预测的输入：A0=i*1, A1=i*2, A2=i*3, A3=i*4, E0=i*5, E1=i*6；Raw 取补码以对齐"Raw 应直通"断言
        C2A4Sample[] samples = MakeSamples(sampleCount);
        var record = new DataCollectorRecord<C2A4DataFrame>
        {
            Source = "CollectorA",
            Timestamp = 0,
            Data = new C2A4DataFrame { SlaveNo = 1, Samples = samples, Timestamp = DateTime.UtcNow, SampleRateHz = 1000 },
        };

        DataCollectorRecord<C2A4DataFrame> result = layer.Apply(record);
        C2A4Sample[] scaled = result.Data.Samples;

        Assert.Equal(sampleCount, scaled.Length);

        // 全量校验每一条：物理值 = src × 2 + 1；Raw 直通
        for (int i = 0; i < sampleCount; i++)
        {
            C2A4Sample src = samples[i];
            C2A4Sample s = scaled[i];

            Assert.Equal(src.A0 * 2.0 + 1.0, s.A0, 6);
            Assert.Equal(src.A1 * 2.0 + 1.0, s.A1, 6);
            Assert.Equal(src.A2 * 2.0 + 1.0, s.A2, 6);
            Assert.Equal(src.A3 * 2.0 + 1.0, s.A3, 6);
            Assert.Equal(src.E0 * 2.0 + 1.0, s.E0, 6);
            Assert.Equal(src.E1 * 2.0 + 1.0, s.E1, 6);

            Assert.Equal(src.RawA0, s.RawA0);
            Assert.Equal(src.RawA1, s.RawA1);
            Assert.Equal(src.RawA2, s.RawA2);
            Assert.Equal(src.RawA3, s.RawA3);
            Assert.Equal(src.RawE0, s.RawE0);
            Assert.Equal(src.RawE1, s.RawE1);
        }
    }

    [Fact]
    public void Apply_LargeBatch_UsesAllocateUninitializedArray_TotalAllocatedBytesCloseToN_x_Sizeof()
    {
        // 分配量应接近 N × sizeof(C2A4Sample) + 常数（record/frame wrapper），而不是 N × 老代码的 200+ 字节。
        // 这条断言与 B2 的分配测试互补：B2 保证"没有每点 2 次数组"；B4 保证"大帧只走一次连续内存分配"。
        const int N = 20000;
        var scaling = new Dictionary<(string, string), ChannelScaling>
        {
            [("CollectorA", C2A4Channels.Analog0)] = new(1.5, 0.0),
        };
        var layer = new C2A4ScalingLayer(new FakeScalingService(scaling));
        var record = new DataCollectorRecord<C2A4DataFrame>
        {
            Source = "CollectorA",
            Timestamp = 0,
            Data = new C2A4DataFrame { SlaveNo = 1, Samples = MakeSamples(N), Timestamp = DateTime.UtcNow, SampleRateHz = 1000 },
        };

        // warm-up 排 JIT 首轮开销
        layer.Apply(record);

        long before = GC.GetAllocatedBytesForCurrentThread();
        layer.Apply(record);
        long after = GC.GetAllocatedBytesForCurrentThread();
        long delta = after - before;

        double perSample = (double)delta / N;
        // sizeof(C2A4Sample)=72；留 48 字节吸收 record wrapper / C2A4DataFrame 头部；
        // 只要 B2+B4 组合不倒，perSample 就应远小于老代码 ~200 字节。
        Assert.True(perSample < 120,
            $"每采样点分配 {perSample:F1} 字节 ≥ 120 阈值——B2 结构内联或 B4 大帧分配可能被回退");
    }

    private static C2A4Sample[] MakeSamples(int n)
    {
        var arr = new C2A4Sample[n];
        for (int i = 0; i < n; i++)
        {
            arr[i] = new C2A4Sample
            {
                A0 = i * 1.0,
                A1 = i * 2.0,
                A2 = i * 3.0,
                A3 = i * 4.0,
                E0 = i * 5.0,
                E1 = i * 6.0,
                RawA0 = -i,
                RawA1 = i + 1,
                RawA2 = i + 2,
                RawA3 = i + 3,
                RawE0 = i + 4,
                RawE1 = i + 5,
            };
        }
        return arr;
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
