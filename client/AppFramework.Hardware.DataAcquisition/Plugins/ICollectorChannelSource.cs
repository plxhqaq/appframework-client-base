namespace AppFramework.Hardware.DataAcquisition.Plugins
{
    /// <summary>
    /// 采集器通道数据源契约：由插件实现，按工位绑定的有序通道列表
    /// 从采集数据流中逐帧取值并封装为帧对象（通道选择由插件封装；
    /// 同一采样点的各通道值同源配对，保证时间不错位）。
    /// </summary>
    public interface ICollectorChannelSource
    {
        /// <summary>插件类型标识（与 CollectorConfig.TypeId 匹配）</summary>
        string TypeId { get; }

        /// <summary>
        /// 订阅指定采集器的多通道数据流（按帧回调）。
        /// </summary>
        /// <param name="collectorName">采集器名称（数据源过滤键）</param>
        /// <param name="channels">有序通道 Id 列表（插件描述符声明；同一采样点的值按此顺序排列）</param>
        /// <param name="onFrame">帧回调（每收到一帧触发一次，整帧样本一次性交付）</param>
        /// <returns>订阅句柄（Dispose 后取消订阅；可 Update 实时重绑）</returns>
        IMultiChannelSubscription Subscribe(string collectorName, IReadOnlyList<string> channels,
            Action<ChannelFrame> onFrame);

        /// <summary>
        /// 请求对指定通道执行硬件清零（由插件用采集器自身的清零指令实现）。
        /// </summary>
        /// <param name="collectorName">采集器名称</param>
        /// <param name="channelId">通道 Id</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>true = 硬件清零已执行；false = 该通道不支持硬件清零（框架回退软件清零）</returns>
        /// <exception cref="ArgumentException">通道 Id 非法（插件描述符未声明）</exception>
        /// <exception cref="InvalidOperationException">采集器不存在等无法执行的情况</exception>
        Task<bool> TryHardwareZeroAsync(string collectorName, string channelId, CancellationToken cancellationToken = default);

        /// <summary>
        /// 读取指定通道的最新实时快照（取自插件内部缓存的最新一帧，用于调试页实时显示）。
        /// 数据已为换算后物理值（总线发布前统一换算）。
        /// </summary>
        /// <param name="collectorName">采集器名称</param>
        /// <param name="channels">要提取的通道 Id 列表（按此顺序返回）</param>
        /// <returns>按指定通道提取的最新一帧；尚无数据时返回 null</returns>
        ChannelFrame? ReadRealtimeSnapshot(string collectorName, IReadOnlyList<string> channels);
    }

    /// <summary>
    /// 多通道订阅句柄：支持运行时更新采集器与通道集合绑定
    /// （实时重绑，同采集器类型内即时生效；通道数量可变）。
    /// </summary>
    public interface IMultiChannelSubscription : IDisposable
    {
        /// <summary>更新订阅的采集器与通道集合绑定。</summary>
        /// <param name="collectorName">采集器名称</param>
        /// <param name="channels">有序通道 Id 列表</param>
        void Update(string collectorName, IReadOnlyList<string> channels);
    }

    /// <summary>
    /// 按帧传递的多通道采样数据：一次回调交付整帧，保证同一采样点的
    /// 各通道值同源配对（Samples[i][c] 对应 ChannelIds[c]，时间不错位）。
    /// </summary>
    /// <param name="CollectorName">采集器名称</param>
    /// <param name="ChannelIds">通道 Id 数组（与绑定顺序一致；绑定不变时引用可跨帧复用）</param>
    /// <param name="Samples">采样点数组，每个元素为各通道值（长度 = ChannelIds.Length）</param>
    public sealed record ChannelFrame(string CollectorName, string[] ChannelIds, double[][] Samples);

    /// <summary>工位↔采集器通道绑定（工位硬件配置解析结果的不可变快照）</summary>
    public sealed record StationCollectorBinding(string CollectorName, string CollectorTypeId,
        IReadOnlyList<string> Channels);
}
