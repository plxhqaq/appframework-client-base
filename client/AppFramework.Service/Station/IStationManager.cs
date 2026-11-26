using AppFramework.Service.Station.Models;

namespace AppFramework.Service.Station
{
    /// <summary>
    /// 工位管理器接口。
    /// 按配置创建工位（从各子系统管理器解析组件并装配），统一管理工位生命周期。线程安全。
    /// </summary>
    public interface IStationManager
    {
        /// <summary>
        /// 按配置创建工位。同名工位已存在时抛出异常
        /// </summary>
        /// <param name="config">工位配置</param>
        /// <returns>创建的工位实例</returns>
        Station CreateStation(StationConfig config);

        /// <summary>
        /// 按名称获取工位，不存在时抛出异常
        /// </summary>
        /// <param name="name">工位名称</param>
        Station GetStation(string name);

        /// <summary>
        /// 更新工位绑定的 PLC 客户端集合（PLC 配置热重载时调用）：
        /// 按「逻辑用途 → PLC 名称」映射重新解析并替换工位绑定，不重建工位与状态机
        /// </summary>
        /// <param name="name">工位名称</param>
        /// <param name="plcClientNames">逻辑用途 → PLC 名称映射（键如 "Main"）</param>
        void UpdateStationPlcClients(string name, IReadOnlyDictionary<string, string> plcClientNames);

        /// <summary>
        /// 获取所有工位
        /// </summary>
        IReadOnlyList<Station> GetAllStations();

        /// <summary>
        /// 启动指定工位：连接硬件 → 启动状态机
        /// </summary>
        /// <param name="name">工位名称</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task StartStationAsync(string name, CancellationToken cancellationToken = default);

        /// <summary>
        /// 硬件恢复后确保工位状态机运行（幂等）：只补启动状态机，不重连硬件、不抛「工位已在运行」异常。
        /// 用于启动时硬件未连接、之后重连成功的自愈场景（由编排层在设备连接事件上调用）
        /// </summary>
        /// <param name="name">工位名称</param>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>true = 本次真正启动了状态机；false = 无需补启动或补启动失败</returns>
        Task<bool> EnsureStationRunningAsync(string name, CancellationToken cancellationToken = default);

        /// <summary>
        /// 停止指定工位：停止状态机 → 断开硬件
        /// </summary>
        /// <param name="name">工位名称</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task StopStationAsync(string name, CancellationToken cancellationToken = default);

        /// <summary>
        /// 启动所有工位。单个失败继续启动下一个，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task StartAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 停止所有工位。单个失败继续停止下一个，不中断整体流程
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        Task StopAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 移除并停止指定工位。工位持有的硬件与状态机实例仍由各管理器管理
        /// </summary>
        /// <param name="name">工位名称</param>
        void RemoveStation(string name);
    }
}
