namespace AppFramework.Core.MessageBus
{
    /// <summary>
    /// 通用消息总线接口。
    /// 按消息类型 <typeparamref name="TMessage"/> 路由，不同系统的消息类型互不干扰。
    /// 用于运动控制、PLC、状态机等子系统之间的跨系统通讯。
    /// </summary>
    public interface IMessageBus
    {
        /// <summary>
        /// 同步发布消息。适用于低延迟控制信号，
        /// 所有订阅者的回调在调用线程上依次执行。
        /// 单个订阅者异常不影响其他订阅者。
        /// </summary>
        /// <typeparam name="TMessage">消息类型</typeparam>
        /// <param name="message">消息实例</param>
        void Publish<TMessage>(TMessage message) where TMessage : notnull;

        /// <summary>
        /// 异步发布消息。异步订阅者按注册顺序依次等待执行，
        /// 单个订阅者异常不影响其他订阅者。
        /// </summary>
        /// <typeparam name="TMessage">消息类型</typeparam>
        /// <param name="message">消息实例</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task PublishAsync<TMessage>(TMessage message, CancellationToken cancellationToken = default) where TMessage : notnull;

        /// <summary>
        /// 订阅指定类型的消息，以同步方式处理。
        /// 处理回调在发布线程执行，UI 消费方需自行通过 Dispatcher 切换线程。
        /// </summary>
        /// <typeparam name="TMessage">消息类型</typeparam>
        /// <param name="handler">同步处理委托</param>
        /// <returns>订阅令牌，Dispose 后取消订阅</returns>
        IDisposable Subscribe<TMessage>(Action<TMessage> handler) where TMessage : notnull;

        /// <summary>
        /// 订阅指定类型的消息，以异步方式处理。
        /// 适合后台消费方（如数据持久化、远程上报等）。
        /// </summary>
        /// <typeparam name="TMessage">消息类型</typeparam>
        /// <param name="handler">异步处理委托</param>
        /// <returns>订阅令牌，Dispose 后取消订阅</returns>
        IDisposable Subscribe<TMessage>(Func<TMessage, CancellationToken, Task> handler) where TMessage : notnull;
    }
}
