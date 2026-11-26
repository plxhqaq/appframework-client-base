using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 数据采集器实例配置（独立保存为 CollectorSettings.json）。
    /// 原为 <see cref="HardwareSettings"/> 的 Collectors 段，G2-2 阶段 C（§3.3-3）按「一类一文件」拆出，
    /// 使采集器段的读写只触及本文件，避免与 PLC/扫码/工位段互相覆写。
    /// 连接参数以字符串字典持久化，键由对应插件描述符声明；插件类型标识见 <see cref="HardwareDeviceTypes"/>。
    /// </summary>
    [ConfigFile("CollectorSettings")]
    public class CollectorSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>数据采集器实例列表（连接参数键由插件描述符声明，存放于 Settings 字典）</summary>
        public List<CollectorConfig> Collectors { get; set; } = [new()];

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }

    /// <summary>数据采集器实例配置（名称 + 插件类型标识 + 插件声明的连接参数字典）</summary>
    public class CollectorConfig
    {
        /// <summary>采集器名称（全局唯一，注册到采集器管理器的唯一标识，即数据源过滤键）</summary>
        public string Name { get; set; } = "采集器-1";

        /// <summary>插件类型标识（与插件描述符 TypeId 匹配，见 HardwareDeviceTypes）</summary>
        public string TypeId { get; set; } = HardwareDeviceTypes.Fy072;

        /// <summary>连接参数（键由插件描述符声明；缺失键运行时回退描述符默认值）</summary>
        public Dictionary<string, string> Settings { get; set; } = new();

        /// <summary>通道显示名自定义（通道 Id → 显示名；空/缺失 = 使用描述符本地化默认名）</summary>
        public Dictionary<string, string> ChannelDisplayNames { get; set; } = new();

        /// <summary>自启动（应用启动后自动连接；关闭后在设备主页手动连接）</summary>
        public bool AutoStart { get; set; } = true;

        /// <summary>自动重连（未连接时由统一重连服务按间隔尝试重新连接）</summary>
        public bool AutoReconnect { get; set; } = false;

        /// <summary>自动重连间隔秒（0 = 指数退避：1s 起步倍增，封顶 60s）</summary>
        [ConfigRange(0, 600, DecimalPlaces = 0, Increment = 1)]
        public int ReconnectIntervalSeconds { get; set; } = 0;
    }
}
