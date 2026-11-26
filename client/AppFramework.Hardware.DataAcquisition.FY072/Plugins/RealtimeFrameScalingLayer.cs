// ============================================================================
//  文件：RealtimeFrameScalingLayer.cs
//  说明：FY072 实时数据帧换算层（IScalingLayer<RealtimeDataFrame> 策略实现）。
//        由采集管道在适配器转换后、发布进事件总线前统一调用：
//        按「采集器名 + 通道」查通道换算表，逐采样点应用
//        物理值 = 原始值 × 换算系数 + 清零值；换算参数为缺省（1.0/0.0）时直通
//        返回原记录（不产生额外分配）。换算表由编排层按工位通道配置派生刷新。
// ============================================================================

using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.FY072.Models;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.FY072.Plugins;

/// <summary>
/// FY072 实时数据帧换算层：发布进事件总线前逐点应用换算系数与软件清零值，
/// 使总线与处理管道等所有消费方看到统一的换算后物理值。
/// </summary>
public sealed class RealtimeFrameScalingLayer : IScalingLayer<RealtimeDataFrame>
{
    private static readonly ChannelScaling Identity = new(1.0, 0.0);

    private readonly IChannelScalingService _scalingService;

    /// <param name="scalingService">通道换算表服务（按采集器 + 通道查询换算参数）</param>
    public RealtimeFrameScalingLayer(IChannelScalingService scalingService)
    {
        _scalingService = scalingService ?? throw new ArgumentNullException(nameof(scalingService));
    }

    /// <inheritdoc />
    public DataCollectorRecord<RealtimeDataFrame> Apply(DataCollectorRecord<RealtimeDataFrame> record)
    {
        ArgumentNullException.ThrowIfNull(record);

        RealtimeSample[]? samples = record.Data.Samples;
        if (samples is null || samples.Length == 0)
        {
            return record;
        }

        ChannelScaling encoder = _scalingService.Get(record.Source, Fy072Channels.Encoder);
        ChannelScaling weight = _scalingService.Get(record.Source, Fy072Channels.Weight);

        // 缺省换算（未配置）：直通返回原记录，不产生额外分配
        if (encoder == Identity && weight == Identity)
        {
            return record;
        }

        var scaled = new RealtimeSample[samples.Length];
        for (int i = 0; i < samples.Length; i++)
        {
            scaled[i] = new RealtimeSample
            {
                Encoder = samples[i].Encoder * encoder.Scale + encoder.Zero,
                Weight = samples[i].Weight * weight.Scale + weight.Zero
            };
        }

        return new DataCollectorRecord<RealtimeDataFrame>
        {
            Source = record.Source,
            Timestamp = record.Timestamp,
            Data = new RealtimeDataFrame
            {
                Remote = record.Data.Remote,
                Timestamp = record.Data.Timestamp,
                Samples = scaled
            },
            Properties = record.Properties
        };
    }
}
