using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 伺服压机实例配置（独立保存为 ServoPressSettings.json）。
    /// 伺服压机不再复用 PLC 段：连接参数（串口/站号等）与设备参数（<see cref="ServoPressInstanceConfig.ParametersJson"/>）
    /// 全部由本段持有，工位只记录「用哪台压机」（<see cref="StationHardwareConfig.ServoPressName"/>）。
    /// 连接参数以字符串字典持久化，键由对应插件描述符声明；插件类型标识见 <see cref="HardwareDeviceTypes"/>。
    /// </summary>
    [ConfigFile("ServoPressSettings")]
    public class ServoPressSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>伺服压机实例列表（连接参数键由插件描述符声明，存放于 Settings 字典）</summary>
        public List<ServoPressInstanceConfig> ServoPresses { get; set; } = [];

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }

    /// <summary>
    /// 伺服压机实例配置（名称 + 插件类型标识 + 插件声明的连接参数字典 + 模块参数负载）。
    /// 设备级参数随实例共享（多工位绑同一台压机时参数不分叉）。
    /// </summary>
    public class ServoPressInstanceConfig
    {
        /// <summary>压机名称（全局唯一，注册到统一硬件注册表的唯一标识）</summary>
        public string Name { get; set; } = "ServoPress1";

        /// <summary>插件类型标识（与插件描述符 TypeId 匹配，见 HardwareDeviceTypes）</summary>
        public string TypeId { get; set; } = HardwareDeviceTypes.XinjeHpfServoPress;

        /// <summary>连接参数（键由插件描述符声明；缺失键运行时回退描述符默认值）</summary>
        public Dictionary<string, string> Settings { get; set; } = new();

        /// <summary>自启动（应用启动后自动连接；关闭后在设备主页手动连接）</summary>
        public bool AutoStart { get; set; } = true;

        /// <summary>自动重连（未连接时由统一重连服务按间隔尝试重新连接）</summary>
        public bool AutoReconnect { get; set; } = true;

        /// <summary>自动重连间隔秒（0 = 指数退避：1s 起步倍增，封顶 60s）</summary>
        [ConfigRange(0, 600, DecimalPlaces = 0, Increment = 1)]
        public int ReconnectIntervalSeconds { get; set; } = 0;

        /// <summary>
        /// 模块参数负载（序列化后的伺服压机参数段：由模块编解码，宿主只搬运不解释）。
        /// 宿主不引用模块类型，参数面板经
        /// <c>ITestModuleDescriptor.CreateHardwareParametersPanel</c> 取得，读写都落在这里。
        /// </summary>
        public string ParametersJson { get; set; } = string.Empty;
    }
}
