namespace AppFramework.Hardware.PLC.Abstractions
{
    /// <summary>
    /// PLC 管理器接口：统一硬件注册表之上的只读视图（G5-2）。
    /// 实例的创建/注册与释放均由注册表统一负责，本接口只提供按名查找与批量连接/断开（只查不写）。
    /// </summary>
    public interface IPlcManager
    {
        /// <summary>
        /// 按名称获取 PLC 客户端，不存在时抛出异常
        /// </summary>
        /// <param name="name">PLC 名称</param>
        IPlcClient Get(string name);

        /// <summary>
        /// 按名称获取 PLC 客户端，不存在时返回 null（空/空白名称视为未绑定，同样返回 null）
        /// </summary>
        /// <param name="name">PLC 名称</param>
        IPlcClient? GetOrDefault(string name);

        /// <summary>
        /// 获取所有已注册的 PLC 客户端
        /// </summary>
        IReadOnlyDictionary<string, IPlcClient> GetAll();

        /// <summary>
        /// 连接所有 PLC。单个失败继续连接下一个，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task ConnectAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 断开所有 PLC。单个失败继续断开下一个，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task DisconnectAllAsync(CancellationToken cancellationToken = default);
    }
}
