// ============================================================================
//  文件：C2A4ScalingLayerAllocationTests.cs
//  说明：阶段 2（性能优化 B2）——用绝对阈值守护"每采样点无堆分配"的语义：
//        ScalingLayer.Apply 处理 N 个采样点的分配总量应近似 N × sizeof(C2A4Sample) = N × 72 字节，
//        而不是老实现里 N × (double[6] + int[6] 头部+数据) ≈ N × 200+ 字节。
//
//        为什么这样测：B2 的核心收益就是把每采样点 2 次数组分配降为 0。任何回归
//        （例如把内联字段改回数组、或在 hot loop 里 new 出装箱）都会让每采样点分配
//        从 72 字节跳回 200 字节以上——用绝对阈值 + 大 N 就能可靠捕获。
//
//        测试用 GC.GetAllocatedBytesForCurrentThread（.NET 核心 API，无外部依赖）：
//        - 只统计当前线程分配，避免并行 xunit 里其他用例污染；
//        - 先跑一次 warm-up 排除 JIT 首轮分配；
//        - 阈值 120 字节/采样点：老代码 ~200+ → 挂；新代码 ~72+ 常数项 → 过；
//          给 12-16 字节余量吸收 scaling[] / DataCollectorRecord 头/对齐抖动。
// ============================================================================

using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.Models;
using AppFramework.Hardware.DataAcquisition.C2A4.Plugins;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Client.Tests.Hardware;

public sealed class C2A4ScalingLayerAllocationTests
{
    private const int BatchSize = 5000;

    [Fact]
    public void Apply_NonIdentityScaling_AllocationPerSampleIsBoundedByStructSize()
    {
        var scaling = new Dictionary<(string, string), ChannelScaling>
        {
            [("CollectorA", C2A4Channels.Analog0)] = new(2.0, 0.0),
        };
        var layer = new C2A4ScalingLayer(new FakeScalingService(scaling));
        C2A4Sample[] samples = MakeSamples(BatchSize);
        DataCollectorRecord<C2A4DataFrame> record = MakeRecord(samples);

        // warm-up：让 JIT 编译 Apply / new C2A4Sample[] 的路径，剔除首轮一次性开销
        layer.Apply(record);

        long before = GC.GetAllocatedBytesForCurrentThread();
        layer.Apply(record);
        long after = GC.GetAllocatedBytesForCurrentThread();
        long delta = after - before;

        double perSample = (double)delta / BatchSize;
        // 结构体本身 72 字节；留 48 字节余量吸收 C2A4DataFrame 数组头 + scaling 表 + record wrapper。
        // 只要 B2 的内联设计不倒，perSample 就应远小于老代码 ~200 字节/采样点。
        Assert.True(perSample < 120,
            $"每采样点分配 {perSample:F1} 字节 ≥ 120 阈值——B2 结构内联可能被回退或 hot loop 里出现了新的分配");
    }

    [Fact]
    public void Apply_StructSizeIs72Bytes_InlinedNoReferences()
    {
        // 双保险：即便上面的分配测试因 JIT 抖动漂移，结构体本身仍受 sizeof 约束
        Assert.Equal(72, System.Runtime.InteropServices.Marshal.SizeOf<C2A4Sample>());
    }

    private static C2A4Sample[] MakeSamples(int n)
    {
        var arr = new C2A4Sample[n];
        for (int i = 0; i < n; i++)
        {
            arr[i] = new C2A4Sample
            {
                A0 = i,
                A1 = i * 0.5,
                A2 = i * 0.25,
                A3 = i * 0.125,
                E0 = i,
                E1 = -i,
                RawA0 = i,
                RawA1 = i,
                RawA2 = i,
                RawA3 = i,
                RawE0 = i,
                RawE1 = i,
            };
        }
        return arr;
    }

    private static DataCollectorRecord<C2A4DataFrame> MakeRecord(C2A4Sample[] samples) => new()
    {
        Source = "CollectorA",
        Timestamp = 0,
        Data = new C2A4DataFrame
        {
            SlaveNo = 1,
            Samples = samples,
            Timestamp = DateTime.UtcNow,
            SampleRateHz = 1000,
        },
    };

    private sealed class FakeScalingService : IChannelScalingService
    {
        private readonly Dictionary<(string, string), ChannelScaling> _table;
        public FakeScalingService(Dictionary<(string, string), ChannelScaling> table) => _table = table;
        public ChannelScaling Get(string collectorName, string channelId) =>
            _table.TryGetValue((collectorName, channelId), out ChannelScaling s) ? s : new ChannelScaling(1.0, 0.0);
        public void ReplaceAll(IEnumerable<ChannelScalingEntry> entries) { /* 本测试未用 */ }
    }
}
