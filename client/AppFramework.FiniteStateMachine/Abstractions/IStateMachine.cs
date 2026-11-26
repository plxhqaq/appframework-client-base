namespace AppFramework.FiniteStateMachine.Abstractions
{
    /// <summary>
    /// 有限状态机接口。
    /// 每个状态机在独立线程运行，事件通过内部队列异步投递。
    /// 线程安全：属性读取与事件投递可在任意线程调用。
    /// </summary>
    public interface IStateMachine : IDisposable
    {
        /// <summary>
        /// 状态机名称（通常与所属工位同名），在管理器内唯一
        /// </summary>
        string Name { get; }

        /// <summary>
        /// 当前状态名称。未启动时为空字符串
        /// </summary>
        string CurrentState { get; }

        /// <summary>
        /// 运行状态
        /// </summary>
        MachineStatus Status { get; }

        /// <summary>
        /// 最近一次事件处理失败的异常全文（进入 <see cref="MachineStatus.Error"/> 时写入；成功恢复后可保留供排查）。
        /// 从未失败时为 null。
        /// </summary>
        string? LastError { get; }

        /// <summary>
        /// 状态机上下文，供外部读取或预置参数
        /// </summary>
        IStateMachineContext Context { get; }

        /// <summary>
        /// 进入状态并完成初始化（OnEnter）后触发，参数为目标状态名称。
        /// 回调在状态机线程执行，UI 消费方需自行切换线程
        /// </summary>
        event EventHandler<string>? StateChanged;

        /// <summary>
        /// 事件处理抛出异常、状态机进入 <see cref="MachineStatus.Error"/> 时触发，携带异常现场。
        /// 回调在状态机循环线程执行；订阅者异常会被状态机捕获记录，不影响事件循环继续。
        /// </summary>
        event EventHandler<StateMachineFaultedEventArgs>? Faulted;

        /// <summary>
        /// 启动状态机并进入初始状态。
        /// 初始状态的 OnEnter 与 Execute 完成后返回
        /// </summary>
        /// <param name="initialState">初始状态名称</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task StartAsync(string initialState, CancellationToken cancellationToken = default);

        /// <summary>
        /// 停止状态机。当前状态 OnExit 完成后线程退出
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task StopAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 投递触发事件。事件进入内部队列，不阻塞调用线程；
        /// 无匹配转换或守卫条件不满足时事件被忽略
        /// </summary>
        /// <param name="eventName">事件名称</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task TriggerEventAsync(string eventName, CancellationToken cancellationToken = default);

        /// <summary>
        /// 获取当前状态下所有可触发的转换事件名称
        /// </summary>
        /// <returns>事件名称列表</returns>
        IReadOnlyList<string> GetAvailableEvents();
    }
}
