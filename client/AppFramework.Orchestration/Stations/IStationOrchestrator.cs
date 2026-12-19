using AppFramework.Module;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>
    /// 工位重绑结果。
    /// </summary>
    /// <param name="NeedRestart">是否需要重启应用生效（工位数量或名称集合变化）</param>
    /// <param name="Applied">成功重绑的工位数</param>
    /// <param name="Failed">失败/无法热应用的项目（名称 + 原因）</param>
    public sealed record RebindResult(bool NeedRestart, int Applied, IReadOnlyList<string> Failed);

    /// <summary>
    /// 工位编排服务。桥接配置系统与工位框架：
    /// 读取硬件配置聚合快照（工位段 StationSettings）中工位数量与工位采集器/PLC/扫码枪绑定配置，
    /// 创建工位状态机并装配工位，统一管理启动/停止时序
    /// （硬件连接由硬件引导服务承接：先连接自启动硬件，再启动状态机；反向停止）。
    /// </summary>
    public interface IStationOrchestrator
    {
        /// <summary>已装配的工位运行时列表（InitializeAsync 之后有效）。
        /// 两层契约（C4/G5-3）：对外只暴露 <see cref="IStationRuntime"/>，不再泄露 Station 实体。</summary>
        IReadOnlyList<IStationRuntime> StationRuntimes { get; }

        /// <summary>
        /// 按工位名称获取工位运行时抽象（曲线快照/档案/结果/主页通用显示面的数据源，
        /// 工位页面 ViewModel 与扫码路由消费）。未初始化或工位不存在时返回 null。
        /// </summary>
        IStationRuntime? GetStationRuntime(string stationName);

        /// <summary>
        /// 按工位名称获取其绑定的测试模块描述符（供主页按模块构造/回退自定义页消费）。未初始化或不存在时返回 null。
        /// </summary>
        ITestModuleDescriptor? GetStationModule(string stationName);

        /// <summary>配置的工位数量（工位段 StationSettings.StationCount 钳制 1-64，未初始化时为 0）</summary>
        int ConfiguredStationCount { get; }

        /// <summary>
        /// 工位装配完成时触发（后台线程，UI 消费方需自行调度线程）。
        /// 初始化失败时同样触发（此时 Stations 可能为空集）。
        /// </summary>
        event EventHandler? StationsInitialized;

        /// <summary>
        /// 初始化：按硬件配置聚合快照逐工位创建状态机
        /// （绑定该工位采集器数据源与 PLC 客户端）→ 装配工位。单工位失败不影响其他工位。
        /// 硬件实例的创建与连接由硬件引导服务承接（本方法只做引用解析）。
        /// </summary>
        Task InitializeAsync(CancellationToken cancellationToken = default);

        /// <summary>启动全部：状态机启动（硬件已由引导服务连接；PLC 已连接时 Connect 幂等）。单工位失败不中断其他</summary>
        Task StartAllAsync(CancellationToken cancellationToken = default);

        /// <summary>停止全部：状态机 → 硬件断开 → 采集器</summary>
        Task StopAllAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 热重载重绑（保存硬件设置后调用）：工位数量与名称集合不变时，
        /// 逐工位重算采集器通道绑定（同类型内）与 PLC 客户端（含地址表）并即时生效；
        /// 数量/名称集合变化时返回 NeedRestart（本次不重绑，提示重启）。
        /// </summary>
        Task<RebindResult> RebindAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 应用工位通道绑定（保存硬件设置后调用）：仅更新工位↔采集器 X/Y 通道绑定，
        /// 即时生效（同采集器类型内）；跨类型/未知采集器跳过并记录日志（重启生效）。
        /// </summary>
        void ApplyChannelBindings();

        /// <summary>
        /// 应用通道换算表（启动装配后、保存换算参数/软件清零值后调用）：
        /// 按工位段通道配置与 ChannelCoefficientSettings /
        /// SoftwareZeroSettings 派生运行时换算表并全量刷新，
        /// 采集器换算层（发布进事件总线前）即时生效。
        /// </summary>
        void ApplyChannelScaling();
    }
}
