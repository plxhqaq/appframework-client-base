namespace AppFramework.Hardware.DataAcquisition.Models
{
    /// <summary>
    /// 数据事件总线可观测性指标快照（F7 §3.8-3）。由 <c>DataEventBus&lt;T&gt;.GetMetrics()</c> 生成，
    /// 供采集器设备调试页展示。所有数值为读取瞬间的快照。
    /// </summary>
    public sealed class DataEventBusMetrics
    {
        /// <summary>事件数据类型名称</summary>
        public required string DataType { get; init; }

        /// <summary>生产者已发布记录总数</summary>
        public long PublishedCount { get; init; }

        /// <summary>中央扇出队列当前积压深度（已发布尚未扇出的记录数）</summary>
        public int CentralQueueDepth { get; init; }

        /// <summary>中央生产者通道是否处于饱和状态（发布端因背压而等待）</summary>
        public bool CentralSaturated { get; init; }

        /// <summary>当前活跃订阅者数量</summary>
        public int ActiveSubscribers { get; init; }

        /// <summary>因连续异常被自动摘除的订阅者累计数量</summary>
        public int RemovedSubscribers { get; init; }

        /// <summary>每个订阅者的明细指标</summary>
        public IReadOnlyList<SubscriberMetrics> Subscribers { get; init; } = [];
    }

    /// <summary>
    /// 单个订阅者的指标快照。
    /// </summary>
    public sealed class SubscriberMetrics
    {
        /// <summary>订阅者 Id</summary>
        public int Id { get; init; }

        /// <summary>处理委托类型名（便于定位是哪个消费方）</summary>
        public required string HandlerType { get; init; }

        /// <summary>丢帧策略</summary>
        public BusDropPolicy Policy { get; init; }

        /// <summary>该订阅者队列容量上界</summary>
        public int Capacity { get; init; }

        /// <summary>该订阅者队列当前深度</summary>
        public int QueueDepth { get; init; }

        /// <summary>已成功处理记录数</summary>
        public long ProcessedCount { get; init; }

        /// <summary>因队列满被丢弃记录数（按策略）</summary>
        public long DroppedCount { get; init; }

        /// <summary>处理过程中抛异常次数（累计）</summary>
        public long FailureCount { get; init; }

        /// <summary>当前连续失败次数（成功一次即归零；达阈值触发自动摘除）</summary>
        public int ConsecutiveFailures { get; init; }

        /// <summary>最近一次端到端延迟（毫秒，从记录时间戳到被消费的时刻）；无数据时为 null</summary>
        public double? LastLatencyMs { get; init; }

        /// <summary>是否已被自动摘除</summary>
        public bool Removed { get; init; }
    }
}
