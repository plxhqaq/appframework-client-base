namespace AppFramework.Hardware.Abstractions;

using AppFramework.Hardware.Addressing;

/// <summary>
/// 通用硬件设备接口（所有硬件必须实现：采集器 / PLC / 扫码枪 / 未来硬件）。
/// 定义设备主页与统一生命周期管理所需的通用信息（名称 / 类型 / 状态 / 连接时间 /
/// 自启动 / 只读配置快照 / 内存日志缓冲）与必须实现的功能（连接 / 断开）。
/// 实现类通常继承 <see cref="HardwareDeviceBase"/> 以获得默认实现。
/// </summary>
public interface IHardwareDevice : IDisposable
{
    /// <summary>
    /// 实例名（全局唯一，注册表键组成部分）
    /// </summary>
    string Name { get; }

    /// <summary>
    /// 插件类型标识（与配置项 TypeId 匹配，如 HardwareDeviceTypes 常量）
    /// </summary>
    string TypeId { get; }

    /// <summary>
    /// 类型显示名本地化资源键（如 HSW_PluginFy072）
    /// </summary>
    string DisplayTypeKey { get; }

    /// <summary>
    /// 硬件类别（采集器 / PLC / 扫码枪 / 其他）
    /// </summary>
    HardwareCategory Category { get; }

    /// <summary>
    /// 当前连接状态
    /// </summary>
    HardwareConnectionState State { get; }

    /// <summary>
    /// 本次连接建立时间（未连接时为 null）
    /// </summary>
    DateTimeOffset? ConnectedAt { get; }

    /// <summary>
    /// 最近一次断开时间（从未断开时为 null）
    /// </summary>
    DateTimeOffset? LastDisconnectedAt { get; }

    /// <summary>
    /// 自启动开关（创建时由配置注入；为 false 时应用启动后需手动连接）
    /// </summary>
    bool AutoStart { get; set; }

    /// <summary>
    /// 自动重连开关（创建时由配置注入；为 true 时未连接状态下由统一重连服务按间隔尝试重连）
    /// </summary>
    bool AutoReconnect { get; set; }

    /// <summary>
    /// 自动重连间隔秒（0 = 指数退避：1s 起步倍增，封顶 60s）
    /// </summary>
    int ReconnectIntervalSeconds { get; set; }

    /// <summary>
    /// 心跳探测方式（统一心跳服务据此对已连接设备判活；None 表示不参与心跳判定）
    /// </summary>
    HeartbeatProbeMode ProbeMode { get; }

    /// <summary>
    /// 通讯地址提供者（逻辑键→物理地址，覆盖所有硬件的统一地址词汇表）。
    /// null = 非地址驱动设备或未声明地址；声明了固定心跳读/写键
    /// （<see cref="HardwareLogicalAddress.HeartbeatRead"/> / <see cref="HardwareLogicalAddress.HeartbeatWrite"/>）
    /// 的设备，在自身 <see cref="ProbeAliveAsync"/> 内按需读/写心跳地址即与统一心跳联动。
    /// </summary>
    IHardwareAddressProvider? CommAddresses { get; }

    /// <summary>
    /// 最近一次心跳探测成功时间（从未成功时为 null）
    /// </summary>
    DateTimeOffset? LastHeartbeatOkAt { get; }

    /// <summary>
    /// 主动探测一次存活（供统一心跳服务调用）。返回 true 表示存活；
    /// 默认视为存活（未实现探测的设备），DataFreshness 设备按最近收帧时间判定。
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>设备是否存活</returns>
    Task<bool> ProbeAliveAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 连接状态变更时触发。可能在任意线程触发，UI 绑定需自行切换线程。
    /// </summary>
    event EventHandler<HardwareStateChangedEventArgs>? StateChanged;

    /// <summary>
    /// 新日志追加时触发。可能在任意线程触发，UI 绑定需自行切换线程。
    /// 设备主页仅置 dirty 标记，由统一的刷新定时器合并读取。
    /// </summary>
    event EventHandler<HardwareLogEntry>? LogAppended;

    /// <summary>
    /// 只读配置快照（已本地化的标签与值，设备主页配置参数区展示用）
    /// </summary>
    IReadOnlyList<HardwareConfigItem> ConfigurationSnapshot { get; }

    /// <summary>
    /// 内存日志缓冲快照（容量固定，超出后覆盖最旧条目）
    /// </summary>
    IReadOnlyList<HardwareLogEntry> LogEntries { get; }

    /// <summary>
    /// 连接硬件（幂等：已连接时直接返回成功；连接中时返回失败）。
    /// 失败时不抛出异常，返回 false 并记录日志与 Error 状态。
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>连接是否成功</returns>
    Task<bool> ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// 断开硬件连接（幂等：未连接时直接返回）。
    /// </summary>
    /// <param name="cancellationToken">取消令牌</param>
    Task DisconnectAsync(CancellationToken cancellationToken = default);
}
