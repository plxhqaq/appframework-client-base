using System.Collections.ObjectModel;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 单个工位的硬件配置行（硬件设置页工位列表项）：
    /// 采集器/仪器/PLC 引用与数据通道勾选（有序多选）+ 图表外观配置；
    /// 各行显隐由模块能力声明驱动（仅显示测试类型必须的硬件配置项）。
    /// 需求4：同时实现 <see cref="IStationHardwareBinding"/>，把同一实例交给模块工位设置面板，
    /// 模块面板用宿主共享模板渲染硬件行，专属参数存 <see cref="ModuleSectionJson"/>。
    /// </summary>
    public class StationSettingItemViewModel : ViewModelBase, IStationHardwareBinding
    {
        private readonly HardwareSettingViewModel _host;
        private string _stationName = string.Empty;
        private string _moduleId = string.Empty;
        private string _collectorName = string.Empty;
        private string _instrumentName = string.Empty;
        private string _androidDeviceName = string.Empty;
        private List<string> _selectedChannels = [];
        private string _plcName = string.Empty;
        private string _servoPressName = string.Empty;
        private string _scannerName = string.Empty;
        private int _plcStationNumber;
        private bool _showsCollector = true;
        private bool _showsChannels = true;
        private bool _showsPlc = true;
        private bool _showsServoPress = true;
        private bool _showsScanner = true;
        private bool _showsInstrument = true;
        private bool _showsAndroidDevice;
        private bool _showsChart = true;

        public StationSettingItemViewModel(HardwareSettingViewModel host)
        {
            _host = host;
        }

        /// <summary>工位名称（全局唯一，作为状态机名称）</summary>
        public string StationName
        {
            get => _stationName;
            set => this.RaiseAndSetIfChanged(ref _stationName, value);
        }

        /// <summary>引用的数据采集器名称（下拉选择；变更时按其描述符重建通道下拉）</summary>
        public string CollectorName
        {
            get => _collectorName;
            set
            {
                if (value == _collectorName)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _collectorName, value);
                _host.OnStationCollectorChanged(this);
            }
        }

        /// <summary>可勾选的数据通道列表（随引用采集器的描述符重建；勾选状态即工位选定通道）</summary>
        public ObservableCollection<ChannelSelectionItemViewModel> ChannelSelections { get; } = [];

        /// <summary>工位选定通道 Id 列表（有序；第 1 个=X 主轴、其余=Y 候选；保存时持久化）</summary>
        public List<string> SelectedChannels
        {
            get => _selectedChannels;
            private set => this.RaiseAndSetIfChanged(ref _selectedChannels, value);
        }

        /// <summary>引用的 PLC 连接名称（下拉选择）</summary>
        public string PlcName
        {
            get => _plcName;
            set => this.RaiseAndSetIfChanged(ref _plcName, value);
        }

        /// <summary>
        /// 工位绑定的伺服压机实例名（下拉选择；空 = 未绑定，运行时回退 PlcName 指向的 RTU 客户端）。
        /// 无联动：压机是独立硬件，工位只是引用，改引用后无需重建其它下拉。
        /// </summary>
        public string ServoPressName
        {
            get => _servoPressName;
            set
            {
                string newValue = value ?? string.Empty;
                if (newValue == _servoPressName)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _servoPressName, newValue);
            }
        }

        /// <summary>绑定的扫码枪实例名（下拉选择；空 = 未绑定，不接收任何扫码枪结果）</summary>
        public string ScannerName
        {
            get => _scannerName;
            set
            {
                string newValue = value ?? string.Empty;
                if (newValue == _scannerName)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _scannerName, newValue);
            }
        }

        /// <summary>PLC 地址工位号（TorqueTestPlcAddresses 的地址基准；0 = 跟随界面工位序号）</summary>
        public int PlcStationNumber
        {
            get => _plcStationNumber;
            set => this.RaiseAndSetIfChanged(ref _plcStationNumber, value);
        }

        /// <summary>工位绑定的仪器实例名（下拉选择；空/无效 = 回退第一个允许的仪器实例）</summary>
        public string InstrumentName
        {
            get => _instrumentName;
            set
            {
                string newValue = value ?? string.Empty;
                if (newValue == _instrumentName)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _instrumentName, newValue);
                this.RaisePropertyChanged(nameof(InstrumentTypeDisplay));
            }
        }

        /// <summary>当前绑定仪表的具体类型显示名（用于避免把仪器大类误当成具体型号）。</summary>
        public string InstrumentTypeDisplay => _host.GetInstrumentTypeDisplay(InstrumentName);

        internal void RefreshInstrumentTypeDisplay()
            => this.RaisePropertyChanged(nameof(InstrumentTypeDisplay));

        /// <summary>工位显式绑定的 Android 设备名称（空 = 未绑定；不触发其它硬件联动）。</summary>
        public string AndroidDeviceName
        {
            get => _androidDeviceName;
            set => SetAndroidDeviceNameCore(value);
        }

        /// <summary>设置 Android 设备绑定（无联动；加载、改名、删除和类型变化回退共用）。</summary>
        internal void SetAndroidDeviceNameCore(string? name)
            => this.RaiseAndSetIfChanged(ref _androidDeviceName, name ?? string.Empty, nameof(AndroidDeviceName));

        /// <summary>可选的采集器名称列表（按本工位模块能力过滤；宿主于能力/设备集变更时重建）</summary>
        public ObservableCollection<string> AvailableCollectors { get; } = [];

        /// <summary>可选的 PLC 名称列表（按本工位模块能力过滤；宿主于能力/设备集变更时重建）</summary>
        public ObservableCollection<string> AvailablePlcs { get; } = [];

        /// <summary>可选的伺服压机名称列表（按本工位模块能力过滤；宿主于能力/设备集变更时重建）</summary>
        public ObservableCollection<string> AvailableServoPresses { get; } = [];

        /// <summary>可选的扫码枪名称列表（首项空串表示未绑定；按本工位模块能力过滤）</summary>
        public ObservableCollection<string> AvailableScanners { get; } = [];

        /// <summary>可选的仪器名称列表（按本工位模块能力过滤；宿主于能力/设备集变更时重建）</summary>
        public ObservableCollection<string> AvailableInstruments { get; } = [];

        /// <summary>可选的 Android 设备名称列表（普通模块为空；Android 模块按显式类型白名单过滤）</summary>
        public ObservableCollection<string> AvailableAndroidDevices { get; } = [];

        /// <summary>本工位归属模块 ID（写入 StationHardwareConfig.ModuleId；变更时触发能力过滤）</summary>
        public string ModuleId
        {
            get => _moduleId;
            set
            {
                string newValue = value ?? string.Empty;
                if (newValue == _moduleId)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _moduleId, newValue);
                _host.OnStationModuleChanged(this);
            }
        }

        /// <summary>可选模块下拉项（全局共享，宿主清单顺序）</summary>
        public IReadOnlyList<PluginTypeOption> AvailableModules => _host.ModuleOptions;

        /// <summary>设置模块 ID（无联动；宿主在加载场景调用）</summary>
        internal void SetModuleIdCore(string moduleId)
            => this.RaiseAndSetIfChanged(ref _moduleId, moduleId ?? string.Empty, nameof(ModuleId));

        /// <summary>设置采集器名称（无联动；宿主在加载/删除回退场景调用）</summary>
        internal void SetCollectorNameCore(string name)
            => this.RaiseAndSetIfChanged(ref _collectorName, name, nameof(CollectorName));

        /// <summary>设置选定通道列表（无联动；宿主在加载/重建场景调用）</summary>
        internal void SetSelectedChannelsCore(IEnumerable<string> channels)
        {
            SelectedChannels = channels?.ToList() ?? [];
        }

        /// <summary>设置 PLC 名称（无联动；宿主在加载/删除回退场景调用）</summary>
        internal void SetPlcNameCore(string name)
            => this.RaiseAndSetIfChanged(ref _plcName, name, nameof(PlcName));

        /// <summary>设置伺服压机绑定（无联动；宿主在加载/删除/新增回退场景调用）</summary>
        internal void SetServoPressNameCore(string name)
            => this.RaiseAndSetIfChanged(ref _servoPressName, name ?? string.Empty, nameof(ServoPressName));

        /// <summary>设置扫码枪绑定（无联动；宿主在加载/删除回退场景调用）</summary>
        internal void SetScannerNameCore(string name)
            => this.RaiseAndSetIfChanged(ref _scannerName, name, nameof(ScannerName));

        /// <summary>设置仪器绑定（无联动；宿主在加载/删除回退场景调用）</summary>
        internal void SetInstrumentNameCore(string name)
            => this.RaiseAndSetIfChanged(ref _instrumentName, name ?? string.Empty, nameof(InstrumentName));

        private string _chartTitle = string.Empty;

        /// <summary>图表总标题（空 = 使用界面语言默认值）</summary>
        public string ChartTitle
        {
            get => _chartTitle;
            set => this.RaiseAndSetIfChanged(ref _chartTitle, value);
        }

        private string _chartXAxisTitle = string.Empty;

        /// <summary>图表 X 轴标题（空 = 使用界面语言默认值）</summary>
        public string ChartXAxisTitle
        {
            get => _chartXAxisTitle;
            set => this.RaiseAndSetIfChanged(ref _chartXAxisTitle, value);
        }

        private string _chartYAxisTitle = string.Empty;

        /// <summary>图表 Y 轴标题（空 = 使用界面语言默认值）</summary>
        public string ChartYAxisTitle
        {
            get => _chartYAxisTitle;
            set => this.RaiseAndSetIfChanged(ref _chartYAxisTitle, value);
        }

        private double _defaultXMin = 0;

        /// <summary>无曲线数据时图表默认 X 轴最小值</summary>
        public double DefaultXMin
        {
            get => _defaultXMin;
            set => this.RaiseAndSetIfChanged(ref _defaultXMin, value);
        }

        private double _defaultXMax = 10;

        /// <summary>无曲线数据时图表默认 X 轴最大值</summary>
        public double DefaultXMax
        {
            get => _defaultXMax;
            set => this.RaiseAndSetIfChanged(ref _defaultXMax, value);
        }

        private double _defaultYMin = 0;

        /// <summary>无曲线数据时图表默认 Y 轴最小值</summary>
        public double DefaultYMin
        {
            get => _defaultYMin;
            set => this.RaiseAndSetIfChanged(ref _defaultYMin, value);
        }

        private double _defaultYMax = 10;

        /// <summary>无曲线数据时图表默认 Y 轴最大值</summary>
        public double DefaultYMax
        {
            get => _defaultYMax;
            set => this.RaiseAndSetIfChanged(ref _defaultYMax, value);
        }

        private double _chartFontSize = 16;

        /// <summary>图表字体大小（刻度/轴标题/总标题/图例等）</summary>
        public double ChartFontSize
        {
            get => _chartFontSize;
            set => this.RaiseAndSetIfChanged(ref _chartFontSize, value);
        }

        /// <summary>是否显示采集器选择行（模块能力声明驱动；空集 = 无关硬件不显示）</summary>
        public bool ShowsCollector
        {
            get => _showsCollector;
            private set => this.RaiseAndSetIfChanged(ref _showsCollector, value);
        }

        /// <summary>是否显示数据通道勾选行（模块未声明所需通道时不显示）</summary>
        public bool ShowsChannels
        {
            get => _showsChannels;
            private set => this.RaiseAndSetIfChanged(ref _showsChannels, value);
        }

        /// <summary>是否显示 PLC 选择行（模块能力声明驱动）</summary>
        public bool ShowsPlc
        {
            get => _showsPlc;
            private set => this.RaiseAndSetIfChanged(ref _showsPlc, value);
        }

        /// <summary>是否显示伺服压机选择行（模块能力声明驱动；白名单非空时显示）</summary>
        public bool ShowsServoPress
        {
            get => _showsServoPress;
            private set => this.RaiseAndSetIfChanged(ref _showsServoPress, value);
        }

        /// <summary>是否显示扫码枪选择行（模块能力声明驱动）</summary>
        public bool ShowsScanner
        {
            get => _showsScanner;
            private set => this.RaiseAndSetIfChanged(ref _showsScanner, value);
        }

        /// <summary>是否显示仪器绑定行（模块能力声明驱动；白名单非空时显示）</summary>
        public bool ShowsInstrument
        {
            get => _showsInstrument;
            private set => this.RaiseAndSetIfChanged(ref _showsInstrument, value);
        }

        /// <summary>是否显示 Android 设备绑定行（仅模块显式声明非空类型白名单时显示）</summary>
        public bool ShowsAndroidDevice
        {
            get => _showsAndroidDevice;
            private set => this.RaiseAndSetIfChanged(ref _showsAndroidDevice, value);
        }

        /// <summary>是否显示图表外观配置区（模块无数据源时不显示）</summary>
        public bool ShowsChart
        {
            get => _showsChart;
            private set => this.RaiseAndSetIfChanged(ref _showsChart, value);
        }

        /// <summary>
        /// 按本工位模块能力声明刷新各行显隐（模块未解析时为 null → 通用硬件行全部显示，保守兼容旧配置）。
        /// 通用硬件（采集器/PLC/扫码枪）判据：能力集合 null = 不限制（显示）、空集 = 不使用（隐藏）、非空白名单 = 显示。
        /// 伺服压机为「按需 opt-in」的独立硬件：仅当模块显式声明非空白名单时才显示（null = 不使用 → 隐藏），
        /// 故只有伺服压机测试类型会出现压机绑定行，其余测试类型不得出现。
        /// </summary>
        /// <param name="capabilities">模块硬件能力声明（null = 未知模块）</param>
        /// <param name="supportsChart">模块是否声明数据源（模块已解析且无数据源时不显示图表配置）</param>
        internal void ApplyVisibility(ModuleCapabilities? capabilities, bool supportsChart)
        {
            ShowsCollector = capabilities?.AllowedCollectorTypeIds is null or { Count: > 0 };
            ShowsChannels = capabilities?.Channels is null or { Count: > 0 };
            ShowsPlc = capabilities?.AllowedPlcTypeIds is null or { Count: > 0 };
            ShowsServoPress = capabilities?.AllowedServoPressTypeIds is { Count: > 0 };
            ShowsScanner = capabilities?.AllowedScanTypeIds is null or { Count: > 0 };
            ShowsInstrument = capabilities?.AllowedInstrumentTypeIds is null or { Count: > 0 };
            ShowsAndroidDevice = capabilities?.ShowsAndroidDevice == true;
            ShowsChart = capabilities is null || supportsChart;
        }

        #region 模块工位专属配置

        /// <summary>
        /// 模块专属工位设置 JSON（模块自定义；宿主不解析、随工位配置保存）。
        /// 由模块工位设置面板经 <see cref="IStationSettingsPanel.WriteTo"/> 回写。
        /// </summary>
        public string? ModuleSectionJson { get; set; }

        private object? _moduleSettingsPanel;

        /// <summary>模块工位设置面板实例（隐式 DataTemplate 按运行时类型渲染）；null = 使用宿主默认硬件绑定面板</summary>
        public object? ModuleSettingsPanel => _moduleSettingsPanel;

        /// <summary>是否由模块面板渲染（面板自身负责硬件绑定行 + 模块专属参数）</summary>
        public bool HasModuleSettingsPanel => _moduleSettingsPanel is not null;

        /// <summary>是否回退宿主默认硬件绑定模板</summary>
        public bool ShowsDefaultHardwarePanel => _moduleSettingsPanel is null;

        /// <summary>当前模块面板契约（用于校验/写回）</summary>
        internal IStationSettingsPanel? SettingsPanel => _moduleSettingsPanel as IStationSettingsPanel;

        internal void SetModuleSettingsPanel(object? panel)
        {
            if (ReferenceEquals(_moduleSettingsPanel, panel))
            {
                return;
            }

            _moduleSettingsPanel = panel;
            this.RaisePropertyChanged(nameof(ModuleSettingsPanel));
            this.RaisePropertyChanged(nameof(HasModuleSettingsPanel));
            this.RaisePropertyChanged(nameof(ShowsDefaultHardwarePanel));
        }

        #endregion

        #region IStationHardwareBinding（需求4：显式实现，集合类型与宿主公开属性不同名同型）

        IReadOnlyList<IStationChannelSelection> IStationHardwareBinding.ChannelSelections => ChannelSelections;

        IReadOnlyList<string> IStationHardwareBinding.AvailableCollectors => AvailableCollectors;

        IReadOnlyList<string> IStationHardwareBinding.AvailablePlcs => AvailablePlcs;

        IReadOnlyList<string> IStationHardwareBinding.AvailableServoPresses => AvailableServoPresses;

        IReadOnlyList<string> IStationHardwareBinding.AvailableScanners => AvailableScanners;

        IReadOnlyList<string> IStationHardwareBinding.AvailableInstruments => AvailableInstruments;

        IReadOnlyList<string> IStationHardwareBinding.AvailableAndroidDevices => AvailableAndroidDevices;

        #endregion
    }
}
