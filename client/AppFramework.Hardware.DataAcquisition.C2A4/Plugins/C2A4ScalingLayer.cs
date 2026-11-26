// ============================================================================
//  文件：C2A4ScalingLayer.cs
//  说明：C2A4 实时数据帧换算层（IScalingLayer<C2A4DataFrame> 策略实现）。
//        采集器已完成卡侧换算（力/扭矩与位移物理值），本层在发布进事件总线前
//        再按「采集器名 + 通道」查工位通道换算表应用框架级换算系数与软件清零值
//        （物理值 = 值 × Scale + Zero），缺省（1.0/0.0）时直通返回原记录不额外分配。
//        与 FY072 RealtimeFrameScalingLayer 语义一致，保证工位通道换算对所有消费方统一生效。
// ============================================================================

using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.Models;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.C2A4.Plugins;

/// <summary>
/// C2A4 实时数据帧换算层：发布进事件总线前逐点应用工位通道换算系数与软件清零值。
/// </summary>
public sealed class C2A4ScalingLayer : IScalingLayer<C2A4DataFrame>
{
    private static readonly ChannelScaling Identity = new(1.0, 0.0);

    /// <summary>阶段 2 B4：大帧切换 AllocateUninitializedArray 的阈值（与 Collector 保持一致）。</summary>
    private const int LohUninitializedThreshold = 1000;

    private readonly IChannelScalingService _scalingService;

    /// <param name="scalingService">通道换算表服务（按采集器 + 通道查询换算参数）</param>
    public C2A4ScalingLayer(IChannelScalingService scalingService)
    {
        _scalingService = scalingService ?? throw new ArgumentNullException(nameof(scalingService));
    }

    /// <inheritdoc />
    public DataCollectorRecord<C2A4DataFrame> Apply(DataCollectorRecord<C2A4DataFrame> record)
    {
        ArgumentNullException.ThrowIfNull(record);

        C2A4Sample[]? samples = record.Data.Samples;
        if (samples is null || samples.Length == 0)
        {
            return record;
        }

        // 逐通道查换算表（索引序与 C2A4Channels.All 一致：Analog0..3 / Encoder0..1）
        string[] channelIds = C2A4Channels.All;
        var scaling = new ChannelScaling[channelIds.Length];
        bool anyScaled = false;
        for (int c = 0; c < channelIds.Length; c++)
        {
            scaling[c] = _scalingService.Get(record.Source, channelIds[c]);
            if (scaling[c] != Identity)
            {
                anyScaled = true;
            }
        }

        // 缺省换算（全部通道未配置）：直通返回原记录，不产生额外分配
        if (!anyScaled)
        {
            return record;
        }

        // 阶段 2（性能优化 B4）：大帧走 AllocateUninitializedArray 跳过 LOH zero-init；下面循环会把
        // 12 个字段写满（与 B2 结构一致），不存在读到未初始化字段的风险。
        C2A4Sample[] scaled = samples.Length >= LohUninitializedThreshold
            ? GC.AllocateUninitializedArray<C2A4Sample>(samples.Length)
            : new C2A4Sample[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            // 阶段 2（性能优化 B2）：内层不再 new double[6]，改为逐字段直取直写。
            // PhysicalAt/RawAt 在 hot loop 中会被 JIT 内联（struct 非虚方法），无派发开销。
            C2A4Sample src = samples[i];
            scaled[i] = new C2A4Sample
            {
                A0 = src.PhysicalAt(0) * scaling[0].Scale + scaling[0].Zero,
                A1 = src.PhysicalAt(1) * scaling[1].Scale + scaling[1].Zero,
                A2 = src.PhysicalAt(2) * scaling[2].Scale + scaling[2].Zero,
                A3 = src.PhysicalAt(3) * scaling[3].Scale + scaling[3].Zero,
                E0 = src.PhysicalAt(4) * scaling[4].Scale + scaling[4].Zero,
                E1 = src.PhysicalAt(5) * scaling[5].Scale + scaling[5].Zero,
                RawA0 = src.RawA0,
                RawA1 = src.RawA1,
                RawA2 = src.RawA2,
                RawA3 = src.RawA3,
                RawE0 = src.RawE0,
                RawE1 = src.RawE1,
            };
        }

        return new DataCollectorRecord<C2A4DataFrame>
        {
            Source = record.Source,
            Timestamp = record.Timestamp,
            Data = new C2A4DataFrame
            {
                SlaveNo = record.Data.SlaveNo,
                Timestamp = record.Data.Timestamp,
                SampleRateHz = record.Data.SampleRateHz,
                Samples = scaled
            },
            Properties = record.Properties
        };
    }
}
