namespace AppFramework.Hardware.ControlCard.Abstractions
{
    /// <summary>
    /// 运动控制卡管理器接口。
    /// 统一管理所有已注册控制卡的生命周期，支持按名称查找。线程安全。
    /// </summary>
    public interface IMotionControlCardManager
    {
        /// <summary>
        /// 注册控制卡。名称重复时抛出异常
        /// </summary>
        /// <param name="card">控制卡实例</param>
        void Register(IMotionControlCard card);

        /// <summary>
        /// 按名称获取控制卡，不存在时抛出异常
        /// </summary>
        /// <param name="name">控制卡名称</param>
        IMotionControlCard Get(string name);

        /// <summary>
        /// 按名称获取控制卡，不存在时返回 null
        /// </summary>
        /// <param name="name">控制卡名称</param>
        IMotionControlCard? GetOrDefault(string name);

        /// <summary>
        /// 获取所有已注册的控制卡
        /// </summary>
        IReadOnlyDictionary<string, IMotionControlCard> GetAll();

        /// <summary>
        /// 连接所有控制卡。单个失败继续连接下一个，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task ConnectAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 断开所有控制卡。单个失败继续断开下一个，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task DisconnectAllAsync(CancellationToken cancellationToken = default);
    }
}
