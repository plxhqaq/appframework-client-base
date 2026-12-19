using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 工位硬件配置（独立保存为 StationSettings.json）。
    /// 原为 <see cref="HardwareSettings"/> 的 StationCount + Stations 两段，G2-2 阶段 C（§3.3-3）按「一类一文件」拆出；
    /// 二者必须同文件：工位数量决定工位列表的生效长度，拆开会互相错配。
    /// 工位仅存对采集器/PLC/扫码枪/伺服压机/仪器/Android 设备的「名称引用」与通道选择，实例本体见 <see cref="CollectorSettings"/>、
    /// <see cref="PlcSettings"/>、<see cref="ScanSettings"/>、<see cref="ServoPressSettings"/>、<see cref="AndroidDeviceSettings"/>。
    /// </summary>
    [ConfigFile("StationSettings")]
    public class StationSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>工位数量（1-64）</summary>
        [ConfigRange(1, 64)]
        public int StationCount { get; set; } = 1;

        /// <summary>工位硬件配置列表（长度按 StationCount 生效，列表不足自动补默认项）</summary>
        public List<StationHardwareConfig> Stations { get; set; } =
        [
            new() { CollectorName = "采集器-1", Channels = ["Encoder", "Weight"], PlcName = "ModbusTcpPlc" }
        ];

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }

    /// <summary>单个工位的硬件配置（采集器/PLC 引用 + 数据通道选择 + 默认测试档案）</summary>
    public class StationHardwareConfig
    {
        /// <summary>工位名称（全局唯一，作为状态机名称）</summary>
        public string StationName { get; set; } = "Station1";

        /// <summary>工位绑定的测试模块标识（空 = 回退首个注册模块，兼容旧配置）</summary>
        public string ModuleId { get; set; } = string.Empty;

        /// <summary>默认测试档案名称（可为空，空时使用档案列表第一个）</summary>
        public string ProfileName { get; set; } = string.Empty;

        /// <summary>工位识别二维码（多工位共享扫码枪时路由目标；空 = 不参与识别）</summary>
        public string StationIdentifyCode { get; set; } = string.Empty;

        /// <summary>
        /// 引用的采集器名称（空/无效 = 回退第一个采集器；模块能力声明不使用采集器时不回退，保持空）
        /// </summary>
        public string CollectorName { get; set; } = string.Empty;

        /// <summary>
        /// 数据通道 Id 列表（有序；插件描述符声明）。约定：第 1 个为 X 主轴通道（编码器/角度），
        /// 第 2 个为 Y 力值通道（模拟量/扭矩）；由 StationChannelResolver 按通道物理量类别规范排序，
        /// 否则 C2A4 描述符把模拟量排在编码器之前会导致两轴数据与单位互换。
        /// 空/无效 = 按角色补足（缺编码器补编码器、缺模拟量补模拟量，其余按描述符顺序）。
        /// </summary>
        public List<string> Channels { get; set; } = [];

        /// <summary>引用的 PLC 连接名称（空/无效 = 回退第一个 PLC；模块能力声明不使用 PLC 时不回退，保持空）</summary>
        public string PlcName { get; set; } = string.Empty;

        /// <summary>
        /// 工位绑定的伺服压机实例名（见 <see cref="ServoPressSettings"/>；空/无效 = 未绑定压机，
        /// 模块运行时回退到 <see cref="PlcName"/> 指向的 PLC 客户端，兼容旧配置）。
        /// </summary>
        public string ServoPressName { get; set; } = string.Empty;

        /// <summary>绑定的扫码枪实例名（空 = 未绑定，不接收任何扫码枪结果）</summary>
        public string ScannerName { get; set; } = string.Empty;

        /// <summary>
        /// 工位绑定的仪器实例名（空/无效 = 回退第一个允许的仪器实例；
        /// 模块能力声明不使用仪器时不回退，保持空）
        /// </summary>
        public string InstrumentName { get; set; } = string.Empty;

        /// <summary>
        /// 工位显式绑定的 Android 设备实例名（空 = 未绑定；名称不存在或类型不被模块允许时清空，
        /// 绝不自动选择首台 Android 设备）。
        /// </summary>
        public string AndroidDeviceName { get; set; } = string.Empty;

        /// <summary>PLC 地址工位号（TorqueTestPlcAddresses 的地址偏移基准；0 = 跟随界面工位序号）</summary>
        [ConfigRange(0, 255, DecimalPlaces = 0, Increment = 1)]
        public int PlcStationNumber { get; set; } = 0;

        /// <summary>图表总标题（空 = 使用界面语言默认值）</summary>
        public string ChartTitle { get; set; } = string.Empty;

        /// <summary>图表 X 轴标题（空 = 使用界面语言默认值）</summary>
        public string ChartXAxisTitle { get; set; } = string.Empty;

        /// <summary>图表 Y 轴标题（空 = 使用界面语言默认值）</summary>
        public string ChartYAxisTitle { get; set; } = string.Empty;

        /// <summary>无曲线数据时图表默认 X 轴最小值（缺省 0）</summary>
        [ConfigRange(-99999, 99999, DecimalPlaces = 1)]
        public double DefaultXMin { get; set; } = 0;

        /// <summary>无曲线数据时图表默认 X 轴最大值（缺省 10）</summary>
        [ConfigRange(-99999, 99999, DecimalPlaces = 1)]
        public double DefaultXMax { get; set; } = 10;

        /// <summary>无曲线数据时图表默认 Y 轴最小值（缺省 0）</summary>
        [ConfigRange(-99999, 99999, DecimalPlaces = 1)]
        public double DefaultYMin { get; set; } = 0;

        /// <summary>无曲线数据时图表默认 Y 轴最大值（缺省 10）</summary>
        [ConfigRange(-99999, 99999, DecimalPlaces = 1)]
        public double DefaultYMax { get; set; } = 10;

        /// <summary>图表字体大小（刻度/轴标题/总标题/图例等，缺省 16）</summary>
        [ConfigRange(6, 72, DecimalPlaces = 0, Increment = 1)]
        public double ChartFontSize { get; set; } = 16;

        /// <summary>
        /// 模块专属的工位设置（需求4：模块自定义 JSON；宿主不解析、原样保存）。
        /// 由模块工位设置面板在保存时经 <c>IStationSettingsPanel.WriteTo</c> 回写；
        /// null/空 = 该工位从未用过模块面板（旧配置），模块面板按默认值渲染。
        /// </summary>
        public string? ModuleSectionJson { get; set; }
    }
}
