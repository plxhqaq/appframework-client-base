namespace AppFramework.FiniteStateMachine.Abstractions
{
    /// <summary>
    /// 状态机管理器接口。
    /// 统一管理所有已注册状态机的生命周期，支持按名称查找。线程安全。
    /// </summary>
    public interface IStateMachineManager
    {
        /// <summary>
        /// 注册状态机。名称重复时抛出异常
        /// </summary>
        /// <param name="stateMachine">状态机实例</param>
        void Register(IStateMachine stateMachine);

        /// <summary>
        /// 按名称获取状态机，不存在时抛出异常
        /// </summary>
        /// <param name="name">状态机名称</param>
        IStateMachine Get(string name);

        /// <summary>
        /// 按名称获取状态机，不存在时返回 null
        /// </summary>
        /// <param name="name">状态机名称</param>
        IStateMachine? GetOrDefault(string name);

        /// <summary>
        /// 获取所有已注册的状态机
        /// </summary>
        IReadOnlyDictionary<string, IStateMachine> GetAll();

        /// <summary>
        /// 启动所有状态机。单个失败继续启动下一个，不中断整体流程
        /// </summary>
        /// <param name="initialState">初始状态名称，对所有状态机一致</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task StartAllAsync(string initialState, CancellationToken cancellationToken = default);

        /// <summary>
        /// 停止所有状态机。单个失败继续停止下一个，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task StopAllAsync(CancellationToken cancellationToken = default);
    }
}
