
namespace AppFramework.Hardware.DataAcquisition.Abstractions
{
    /// <summary>
    /// 数据采集器管理器接口：统一硬件注册表之上的只读视图（G5-2）。
    /// 采集器实例的创建/注册与释放均由注册表统一负责，本接口只提供查找与批量启停（只查不写）。
    /// 采集器的连接/断开由统一硬件抽象（<see cref="AppFramework.Hardware.Abstractions.IHardwareDevice"/>）提供，
    /// 本接口的 StartAll/StopAll 语义等同于"连接全部/断开全部"。
    /// </summary>
    public interface IDataCollectorManager
    {
        /// <summary>
        /// 所有已注册的采集器（只读快照）
        /// </summary>
        IReadOnlyList<IDataCollector> Collectors { get; }

        /// <summary>
        /// 连接所有未连接的采集器。单个失败记录日志后继续，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task StartAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 断开所有已连接的采集器。单个失败继续断开下一个，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task StopAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 按名称获取采集器实例
        /// </summary>
        /// <param name="name">采集器名称</param>
        /// <returns>采集器实例，未找到时返回 null</returns>
        IDataCollector? GetCollector(string name);

        /// <summary>
        /// 按名称获取采集器实例并转换为指定类型
        /// </summary>
        /// <typeparam name="T">目标采集器类型</typeparam>
        /// <param name="name">采集器名称</param>
        /// <returns>转换后的采集器实例，未找到或类型不匹配时返回 null</returns>
        T? GetCollector<T>(string name) where T : class, IDataCollector;
    }
}
