// ============================================================================
//  文件：ICollectorBusCoordinator.cs
//  说明：采集器「跨实例总线协调器」契约（针对走总线协议、必须统一启动的采集卡，
//        如 C2A4）。此类采集卡的全局初始化（枚举网卡拼串 + 总线 init）与定时器
//        启动/重启必须跨全部同类型卡一次性完成，无法由单个采集器实例独立处理。
//        由具体插件（如 C2A4）实现并注册为单例；硬件引导服务按 TypeId 命中后，
//        在连接本类别采集器前调用一次 EnsureBusReady，在增删改后调用 Restart。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.Plugins
{
    /// <summary>
    /// 采集器跨实例总线协调器：把「同类型多张卡」的全局初始化/统一启动/重启集中处理。
    /// 各采集器实例的连接仅附着已就绪总线，不再自行触发全局初始化。
    /// </summary>
    public interface ICollectorBusCoordinator
    {
        /// <summary>插件类型标识（与 CollectorConfig.TypeId 匹配，用于按类别命中协调器）</summary>
        string TypeId { get; }

        /// <summary>
        /// 确保总线就绪（幂等）：读取全部本类型卡配置 → 按从站号升序拼接网口串 →
        /// 全局初始化 → 对每卡统一启动采样定时器。以「网卡串 + 速率集合」为幂等键，
        /// 重复调用若无变化不重复初始化。
        /// </summary>
        /// <returns>总线就绪返回 true；无硬件/枚举不到从站返回 false（采集器据此降级）。</returns>
        bool EnsureBusReady();

        /// <summary>
        /// 重启总线：停止全部卡定时器并重新执行 <see cref="EnsureBusReady"/>
        /// （用于配置增删改后的「必须一起重启」）。
        /// </summary>
        void Restart();
    }
}
