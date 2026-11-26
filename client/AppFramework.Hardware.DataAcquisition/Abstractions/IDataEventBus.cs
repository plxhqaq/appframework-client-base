using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>
    /// 泛型数据事件总线接口。
    /// 基于 <see cref="System.Threading.Channels.Channel{T}"/> 实现异步发布/订阅，
    /// 支持背压控制和并发安全。每种数据类型对应一个独立的总线实例。
    /// </summary>
    /// <typeparam name="T">事件数据类型</typeparam>
    public interface IDataEventBus<T>
    {
        /// <summary>
        /// 将数据记录发布到事件总线。
        /// 当 Channel 容量已满时异步等待（背压控制），不阻塞调用线程。
        /// </summary>
        /// <param name="record">数据记录</param>
        /// <param name="cancellationToken">取消令牌</param>
        ValueTask PublishAsync(DataCollectorRecord<T> record, CancellationToken cancellationToken = default);

        /// <summary>
        /// 订阅事件总线，以异步方式处理每条数据记录。
        /// 适合后台消费方（如数据持久化、远程上报等）。
        /// </summary>
        /// <param name="handler">异步处理委托</param>
        /// <returns>订阅令牌，Dispose 后取消订阅</returns>
        IDisposable Subscribe(Func<DataCollectorRecord<T>, CancellationToken, Task> handler);

        /// <summary>
        /// 订阅事件总线并指定该订阅者的丢帧策略与队列容量（F7 §3.8-1/4）。
        /// 每个订阅者拥有独立有界队列与消费任务，慢消费者只拖累自己。
        /// </summary>
        /// <param name="handler">异步处理委托</param>
        /// <param name="policy">队列满时的丢帧策略</param>
        /// <param name="capacity">该订阅者队列容量上界</param>
        /// <returns>订阅令牌，Dispose 后取消订阅</returns>
        IDisposable Subscribe(Func<DataCollectorRecord<T>, CancellationToken, Task> handler, BusDropPolicy policy, int capacity);

        /// <summary>
        /// 订阅事件总线，以同步方式处理每条数据记录。
        /// 处理回调在线程池线程执行，UI 消费方需自行通过 Dispatcher 切换线程。
        /// </summary>
        /// <param name="handler">同步处理委托</param>
        /// <returns>订阅令牌，Dispose 后取消订阅</returns>
        IDisposable Subscribe(Action<DataCollectorRecord<T>> handler);

        /// <summary>
        /// 获取总线当前可观测性指标快照（F7 §3.8-3），供采集器调试页展示。
        /// </summary>
        DataEventBusMetrics GetMetrics();
    }
}
