// ============================================================================
//  文件：IChannelScalingService.cs
//  说明：通道换算表服务契约。维护「采集器 + 通道」维度的换算参数
//        （换算系数 + 软件清零值），由编排层从工位通道配置派生并全量刷新；
//        各采集器插件的换算层（IScalingLayer 实现）在此查表应用。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>通道换算参数：换算系数 + 软件清零值（物理值 = 原始值 × 系数 + 清零值）</summary>
    public readonly record struct ChannelScaling(double Scale, double Zero);

    /// <summary>通道换算表条目（采集器名称 + 通道 Id → 换算参数）</summary>
    public sealed record ChannelScalingEntry(string CollectorName, string ChannelId, double Scale, double Zero);

    /// <summary>
    /// 通道换算表服务：维护「采集器 + 通道」维度的换算参数，
    /// 由编排层从工位通道配置（换算系数 / 软件清零值）派生并全量刷新。
    /// 换算层实现（各采集器插件的 IScalingLayer 策略）在此查表应用。
    /// </summary>
    public interface IChannelScalingService
    {
        /// <summary>查询换算参数（未配置的采集器/通道返回缺省 Scale=1.0、Zero=0.0）</summary>
        ChannelScaling Get(string collectorName, string channelId);

        /// <summary>全量替换换算表（原子生效，可并发读取）</summary>
        void ReplaceAll(IEnumerable<ChannelScalingEntry> entries);
    }
}
