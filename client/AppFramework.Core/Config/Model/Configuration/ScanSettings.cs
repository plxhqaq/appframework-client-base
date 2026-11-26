using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 扫码枪实例配置（独立保存为 ScanSettings.json）。
    /// 原为 <see cref="HardwareSettings"/> 的 Scanners 段，G2-2 阶段 C（§3.3-3）按「一类一文件」拆出。
    /// 连接参数以字符串字典持久化，键由对应插件描述符声明；插件类型标识见 <see cref="HardwareDeviceTypes"/>。
    /// </summary>
    [ConfigFile("ScanSettings")]
    public class ScanSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>扫码枪实例列表（连接参数键由插件描述符声明，存放于 Settings 字典）</summary>
        public List<ScanInstanceConfig> Scanners { get; set; } = [];

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }

    /// <summary>扫码枪实例配置（名称 + 插件类型标识 + 插件声明的连接参数字典 + 取码模式）</summary>
    public class ScanInstanceConfig
    {
        /// <summary>扫码枪名称（全局唯一，注册到硬件注册表的唯一标识）</summary>
        public string Name { get; set; } = "Scanner1";

        /// <summary>插件类型标识（与插件描述符 TypeId 匹配，见 HardwareDeviceTypes）</summary>
        public string TypeId { get; set; } = HardwareDeviceTypes.ScanSerial;

        /// <summary>自启动（应用启动后自动连接；关闭后在设备主页手动连接）</summary>
        public bool AutoStart { get; set; } = true;

        /// <summary>自动重连（未连接时由统一重连服务按间隔尝试重新连接）</summary>
        public bool AutoReconnect { get; set; } = false;

        /// <summary>自动重连间隔秒（0 = 指数退避：1s 起步倍增，封顶 60s）</summary>
        [ConfigRange(0, 600, DecimalPlaces = 0, Increment = 1)]
        public int ReconnectIntervalSeconds { get; set; } = 0;

        /// <summary>自动扫码（进入扫码状态时按间隔发送触发指令；仅支持自动扫码的插件生效）</summary>
        public bool AutoScan { get; set; } = false;

        /// <summary>自动扫码触发指令（字符串，经 ScanUtils.Send 发送）</summary>
        public string AutoScanCommand { get; set; } = string.Empty;

        /// <summary>触发指令发送间隔毫秒（默认 1000）</summary>
        [ConfigRange(1, 60000, DecimalPlaces = 0, Increment = 1)]
        public int ScanTriggerIntervalMs { get; set; } = 1000;

        /// <summary>自动扫码触发超时毫秒（0 = 无超时限制；超时未收到码自动返回待机）</summary>
        [ConfigRange(0, 600000, DecimalPlaces = 0, Increment = 1)]
        public int ScanTriggerTimeoutMs { get; set; } = 0;

        /// <summary>
        /// USB 键盘仿真枪「连续出码」判定的相邻按键事件最大间隔毫秒（仅 ScanUsb 类型生效）。
        /// 老程序沿用 500ms，现场人工用实体键盘快速录入末尾敲回车时会被误判为一次出码；
        /// 枪出码的逐字符间隔实测在十几毫秒内，故默认收敛到 100ms。
        /// 若某型号枪出码更慢出现漏判，按实测上调；若仍出现手打误判，继续下调。
        /// </summary>
        [ConfigRange(10, 500, DecimalPlaces = 0, Increment = 1)]
        public int WedgeBurstIntervalMs { get; set; } = 100;

        /// <summary>取码方式（多工位共用扫码枪时的条码路由策略）</summary>
        public ScanCodeRoutingMode CodeRoutingMode { get; set; } = ScanCodeRoutingMode.IdentifySwitch;

        /// <summary>连接参数（键由插件描述符声明；缺失键运行时回退描述符默认值）</summary>
        public Dictionary<string, string> Settings { get; set; } = new();
    }
}
