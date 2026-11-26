// ============================================================================
//  文件：IRawCollectorSnapshotSource.cs
//  说明：采集器「原始值快照」契约（设备功能窗口·采集器通用页取数用）。
//        现有 ICollectorChannelSource 只给换算后物理值；本契约补充一条按采集器
//        名称读取「最新一帧原始直出值（未经换算系数/清零）+ 采样率」的通道。
//        由具体采集器插件（如 FY072）实现并注册；通用页无匹配实现时优雅降级显示 --。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.Plugins
{
    /// <summary>
    /// 采集器原始值快照源（按 TypeId 匹配插件；与换算后物理值通道并行，互不影响）。
    /// </summary>
    public interface IRawCollectorSnapshotSource
    {
        /// <summary>插件类型标识（与 CollectorConfig.TypeId / 设备 TypeId 匹配）</summary>
        string TypeId { get; }

        /// <summary>
        /// 读取指定采集器最新一帧的原始值快照（未换算）。
        /// </summary>
        /// <param name="collectorName">采集器实例名</param>
        /// <returns>快照；采集器不存在或尚无数据时返回 null</returns>
        RawChannelSnapshot? Read(string collectorName);
    }

    /// <summary>
    /// 一次原始值快照（采集器直出、未经换算）。
    /// </summary>
    /// <param name="CollectorName">采集器名称</param>
    /// <param name="Channels">各通道原始值（顺序按插件声明通道）</param>
    /// <param name="Timestamp">该帧采集/接收时间</param>
    /// <param name="SampleRateHz">采样率估计（Hz，不可得时为 null）</param>
    public sealed record RawChannelSnapshot(
        string CollectorName,
        IReadOnlyList<RawChannelValue> Channels,
        DateTimeOffset Timestamp,
        double? SampleRateHz);

    /// <summary>单个通道的原始直出值。</summary>
    /// <param name="ChannelId">通道 Id</param>
    /// <param name="RawValue">原始值（未换算）</param>
    public sealed record RawChannelValue(string ChannelId, double RawValue);
}
