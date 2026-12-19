
namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 硬件配置聚合读模型（<b>不落盘</b>）：把六个独立配置文件（<see cref="CollectorSettings"/>、
    /// <see cref="PlcSettings"/>、<see cref="ScanSettings"/>、<see cref="InstrumentSettings"/>、
    /// <see cref="ServoPressSettings"/>、<see cref="StationSettings"/>）装配成一个对象，
    /// 供读密集的编排/装配/UI 消费者一次取全。
    ///
    /// 【历史】G2-2 阶段 C（§3.3-3）之前，本类是单一 <c>[ConfigFile("HardwareSettings")]</c> 配置类，
    /// 五段数据挤在一个 json 里、保存走全量覆写。拆分后每个配置段各自成文件，本类降级为内存 DTO。
    ///
    /// 【切勿再用 ConfigManager 直接读写本类】：文件名解析在无 <c>[ConfigFile]</c> 时退化为「类名.json」，
    /// 即 <c>Get&lt;HardwareSettings&gt;()</c> 仍会命中 HardwareSettings.json —— 而该文件在迁移后已被归档，
    /// 任何读写都会拿默认值重建一份<b>陈旧副本</b>并静默生效（现场表现为改了配置不生效）。
    /// 因此本类同时去掉了 <c>IConfigItem</c>：编译器会拦住 <c>Reset&lt;HardwareSettings&gt;()</c>，
    /// 读请走 <see cref="HardwareConfigFacadeExtensions.ReadHardware"/>，写请针对具体段类型 <c>Update&lt;XxxSettings&gt;</c>。
    /// </summary>
    public class HardwareSettings
    {
        /// <summary>工位数量（1-64）</summary>
        public int StationCount { get; set; } = 1;

        /// <summary>数据采集器实例列表（连接参数键由插件描述符声明，存放于 Settings 字典）</summary>
        public List<CollectorConfig> Collectors { get; set; } = [new()];

        /// <summary>PLC 连接实例列表（连接参数键由插件描述符声明，存放于 Settings 字典）</summary>
        public List<PlcConnectionConfig> Plcs { get; set; } = [new()];

        /// <summary>工位硬件配置列表（长度按 StationCount 生效，列表不足自动补默认项）</summary>
        public List<StationHardwareConfig> Stations { get; set; } =
        [
            new() { CollectorName = "采集器-1", Channels = ["Encoder", "Weight"], PlcName = "ModbusTcpPlc" }
        ];

        /// <summary>扫码枪实例列表（连接参数键由插件描述符声明，存放于 Settings 字典）</summary>
        public List<ScanInstanceConfig> Scanners { get; set; } = [];

        /// <summary>仪器实例列表（连接参数键由插件描述符声明，存放于 Settings 字典）</summary>
        public List<InstrumentInstanceConfig> Instruments { get; set; } = [];

        /// <summary>伺服压机实例列表（连接参数与设备参数键由插件描述符/模块声明，存放于 Settings 与 ParametersJson）</summary>
        public List<ServoPressInstanceConfig> ServoPresses { get; set; } = [];

        /// <summary>ADB 安卓设备实例列表</summary>
        public List<AndroidDeviceInstanceConfig> AndroidDevices { get; set; } = [];
    }
}
