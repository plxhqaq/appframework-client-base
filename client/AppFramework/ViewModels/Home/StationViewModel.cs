using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Composition;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Core.Utils;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Module;
using AppFramework.Orchestration.Stations;
using AppFramework.Orchestration.Stations.Models;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;
// 项目级 using 引入 System.Drawing，显式限定 WPF Media 类型避免 Brush/Color 二义性
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;
using MediaColor = System.Windows.Media.Color;
using MediaColorConverter = System.Windows.Media.ColorConverter;
using MediaSolidColorBrush = System.Windows.Media.SolidColorBrush;
using WpfApplication = System.Windows.Application;

namespace AppFramework.ViewModels.Home
{
    /// <summary>
    /// 工位页面 ViewModel。由容器托管的 <see cref="AppFramework.Services.IStationViewModelFactory"/> 按工位创建
    /// （服务依赖经工厂从容器解析，工位运行时在调用时传入），
    /// 聚合工位状态显示、档案选择、手动条码与测试项结果。
    /// 曲线实时数据由 View 通过 <see cref="Context"/> 快照定时拉取渲染，
    /// 保证图表与数据处理引擎输入一致（所见即所判）。
    /// 档案列表增删改名或内容保存均由 <see cref="IProfileManager.ProfilesChanged"/> 联动刷新
    /// （重载当前档案实例，非测试中同步重建占位行）。
    /// </summary>
    public class StationViewModel : ViewModelBase, IDisposable
    {
        private readonly IStationRuntime _context;
        private readonly IProfileManager _profileManager;
        private readonly IConfigManager _configManager;
        private readonly INotificationService _notification;
        private readonly ITestResultPersistenceService _persistenceService;
        private readonly IScanManager _scanManager;
        private readonly SysSharedResources _sysSharedResources;
        private readonly ResultUploadPayloadAssembler? _uploadAssembler;
        private readonly ResultUploadDispatcher? _uploadDispatcher;
        private readonly UploadPlanProvider? _uploadPlanProvider;
        private readonly IStationChannelReadout? _channelReadout;
        private string _currentStateName = string.Empty;

        /// <summary>
        /// 创建工位页面 ViewModel。
        /// </summary>
        /// <param name="context">工位运行时（状态机/曲线快照/档案/结果数据源，编排服务装配时捕获）</param>
        /// <param name="profileManager">档案管理器（档案下拉数据源）</param>
        /// <param name="configManager">配置管理器（档案选择持久化到工位段 StationSettings）</param>
        /// <param name="persistenceService">测试结果持久化服务（DB 总保存 + 开关控制的文件落盘）</param>
        /// <param name="scanManager">扫码枪管理器（刷新工位识别码后即时重建路由）</param>
        /// <param name="uploadPlanProvider">模块上传编排解析器（需求2；未注册容器时为 null = 全量上传）</param>
        /// <param name="stationChannelReadout">顶部实时通道读数来源（模块按需贡献；null = 不显示卡片）</param>
        public StationViewModel(IStationRuntime context, IProfileManager profileManager, IConfigManager configManager, ITestResultPersistenceService persistenceService, IScanManager scanManager, INotificationService notification, SysSharedResources sysSharedResources, ResultUploadPayloadAssembler? uploadAssembler = null, ResultUploadDispatcher? uploadDispatcher = null, UploadPlanProvider? uploadPlanProvider = null, IStationChannelReadout? stationChannelReadout = null)
        {
            _context = context;
            _profileManager = profileManager;
            _configManager = configManager;
            _persistenceService = persistenceService ?? throw new ArgumentNullException(nameof(persistenceService));
            _scanManager = scanManager ?? throw new ArgumentNullException(nameof(scanManager));
            _notification = notification;
            _sysSharedResources = sysSharedResources ?? throw new ArgumentNullException(nameof(sysSharedResources));
            // 阶段 E：上传为可选旁路（未注册容器时为 null，不影响测试与落库主链路）
            _uploadAssembler = uploadAssembler;
            _uploadDispatcher = uploadDispatcher;
            _uploadPlanProvider = uploadPlanProvider;
            _channelReadout = stationChannelReadout;
            StationName = context.StationName;
            StationNumber = _context.StationNumber;
            _currentStateName = context.StateMachine.CurrentState;

            // 档案下拉：首项为空 = 无档案（无默认档案概念，未选择即无档案，
            // 图表正常显示，仅无测试项判定）
            List<string> profiles = [string.Empty, .. profileManager.GetProfileNamesByModule(context.ModuleId)];
            _profiles = profiles;

            // 上次选择的档案已被删除时归一为无档案
            _selectedProfile = profiles.Contains(context.ProfileName) ? context.ProfileName : string.Empty;

            // 状态机线程 → UI 线程（事件回调在状态机线程执行）
            context.StateMachine.StateChanged += OnStateChanged;

            // F1-①：状态机事件处理异常进入 Error 时告警（回调在循环线程，处理器内切回 UI 线程）
            context.StateMachine.Faulted += OnStateMachineFaulted;

            // 序列号在状态后台轮询中消费后才写入（进入校验状态时仍为空），
            // 靠此事件才能把手动设置/扫码通过的序列号反映到测试信息卡片
            _context.SerialNumberChanged += OnSerialNumberChanged;

            // 语言切换时刷新状态文本
            LanguageManager.Instance.PropertyChanged += OnLanguageChanged;

            // 档案增删改名后联动刷新下拉列表
            _profileManager.ProfilesChanged += OnProfilesChanged;

            // 扫码枪目标工位变化（扫描工位码/点击选择/清除）：刷新工位码区域状态
            _scanManager.TargetChanged += OnScanTargetChanged;

            // 自动扫码触发超时（ScanManager 已回退待机）：本工位提示
            _scanManager.AutoScanTimeout += OnAutoScanTimeout;

            // PLC 自动重连成功后自动补发一次当前档案运行参数
            // （未连接期间保存/切换档案的下发会失败，重连后补齐；
            // 事件可能在任意线程触发，处理器内切回 UI 线程）
            if (_context.PlcClient is IHardwareDevice plcDevice)
            {
                plcDevice.StateChanged += OnPlcStateChanged;
            }

            ConfirmBarcodeCommand = ReactiveCommand.Create(ConfirmBarcode);
            ClearBarcodeCommand = ReactiveCommand.Create(ClearBarcode);
            RefreshIdentifyCodeCommand = ReactiveCommand.Create(RefreshIdentifyCode);
            ExportIdentifyCodeImageCommand = ReactiveCommand.Create(ExportIdentifyCodeImage);
            SelectStationCommand = ReactiveCommand.Create(SelectStation);

            // 工位识别码（旧程序同款格式 >!`GUID`!<：读取持久化识别码并生成展示二维码；
            // 展示条件由 RefreshIdentifyCodeVisibility 按扫码枪绑定关系计算）
            _identifyCode = LoadIdentifyCode();
            _qrCodeImage = CreateQRCodeImage(_identifyCode);
            RefreshIdentifyCodeVisibility();

            // 启动即按当前档案预填占位行（提前展示将要测试的项）
            RebuildPlaceholderItems();
        }

        #region 工位信息

        /// <summary>工位名称（全局唯一）</summary>
        public string StationName { get; }

        /// <summary>工位号（从 1 开始）</summary>
        public int StationNumber { get; }

        /// <summary>工位运行时（View 渲染桥拉取曲线快照/结果；面向 IStationRuntime 抽象，不认识具体模块）</summary>
        public IStationRuntime Runtime => _context;

        /// <summary>状态机当前状态名（内部常量，英文）</summary>
        public string CurrentStateName => _currentStateName;

        /// <summary>本地化状态文本（模块负责本地化，主页仅消费显示名）</summary>
        public string StateText => _context.CurrentStateDisplayName;

        /// <summary>测试进行中（阶段判定由模块映射，主页不认识具体状态常量）</summary>
        public bool IsTesting => _context.IsTesting;

        #endregion

        #region 工位识别码

        /// <summary>工位识别码展示边长(px)（与旧程序工位画面 65×65 展示一致）</summary>
        private const int QRCodeDisplaySize = 64;

        private string _identifyCode = string.Empty;

        /// <summary>工位识别码（旧程序同款格式 &gt;!`GUID`!&lt;；扫码枪切换目标工位的凭据）</summary>
        public string IdentifyCode
        {
            get => _identifyCode;
            private set => this.RaiseAndSetIfChanged(ref _identifyCode, value);
        }

        private BitmapSource? _qrCodeImage;

        /// <summary>工位识别码二维码图像（主页工位面板展示；识别码为空时为 null）</summary>
        public BitmapSource? QRCodeImage
        {
            get => _qrCodeImage;
            private set => this.RaiseAndSetIfChanged(ref _qrCodeImage, value);
        }

        private bool _isIdentifyCodeAreaVisible;

        /// <summary>
        /// 工位识别码区域是否可见：本工位绑定的扫码枪被多个工位共用（重复绑定）且
        /// 取码方式为"工位识别码切换"时展示（扫码枪需先扫工位码路由目标）；其余情况
        /// （一对一绑定 / 未绑定 / 空闲抢占）直接按绑定枪取码，无需展示。
        /// </summary>
        public bool IsIdentifyCodeAreaVisible
        {
            get => _isIdentifyCodeAreaVisible;
            private set => this.RaiseAndSetIfChanged(ref _isIdentifyCodeAreaVisible, value);
        }

        private bool _showIdentifyCode;

        /// <summary>是否展示工位识别码二维码（区域可见且未被选中时；选中后由选中图案替代，防重复扫描）</summary>
        public bool ShowIdentifyCode
        {
            get => _showIdentifyCode;
            private set => this.RaiseAndSetIfChanged(ref _showIdentifyCode, value);
        }

        private bool _isStationSelected;

        /// <summary>本工位是否被绑定扫码枪选中（目标指向本工位）：显示选中图案，标示被选中工位</summary>
        public bool IsStationSelected
        {
            get => _isStationSelected;
            private set => this.RaiseAndSetIfChanged(ref _isStationSelected, value);
        }

        /// <summary>点击选择本工位命令（等同扫描本工位识别码：切换绑定扫码枪目标）</summary>
        public ReactiveCommand<RxVoid, RxVoid> SelectStationCommand { get; }

        /// <summary>刷新工位识别码命令（确认后重新生成，持久化并即时生效扫码路由）</summary>
        public ReactiveCommand<RxVoid, RxVoid> RefreshIdentifyCodeCommand { get; }

        /// <summary>导出工位识别码图片命令（500×500 二维码 + 工位号标题条，与旧程序一致）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ExportIdentifyCodeImageCommand { get; }

        #endregion

        #region 实时通道读数（顶栏卡片）

        private bool _isChannelReadoutVisible;

        /// <summary>
        /// 顶栏实时通道读数卡片是否可见：模块贡献了读数来源且工位已绑定通道
        /// （未绑定时不显示，避免空卡片占用顶栏宽度）。
        /// </summary>
        public bool IsChannelReadoutVisible
        {
            get => _isChannelReadoutVisible;
            private set => this.RaiseAndSetIfChanged(ref _isChannelReadoutVisible, value);
        }

        /// <summary>顶栏通道读数行（最多两项 = 两通道；顺序与工位绑定通道一致，X 在前）</summary>
        public ObservableCollection<StationChannelReadingViewModel> ChannelReadings { get; } = [];

        /// <summary>
        /// 刷新顶栏实时通道读数卡片（View 渲染定时器节流 200ms 调用，与设备调试页同节奏）：
        /// 模块未贡献读数来源时直接返回；读数异常隔离（仅记日志），不打断主页其它刷新。
        /// </summary>
        public void RefreshChannelReadout()
        {
            if (_channelReadout is null)
            {
                return;
            }

            IReadOnlyList<StationChannelReading> readings;
            try
            {
                readings = _channelReadout.Read();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"工位 {StationName} 读取实时通道读数失败：{ex.Message}", "Station", category: LogCategory.Device);
                return;
            }

            if (readings.Count == 0)
            {
                // 未绑定通道：隐藏并清空行（绑定后重新出现）
                if (ChannelReadings.Count > 0)
                {
                    ChannelReadings.Clear();
                }

                IsChannelReadoutVisible = false;
                return;
            }

            SyncChannelReadings(readings);
            IsChannelReadoutVisible = true;
        }

        /// <summary>按读数数量增删行并就地更新文本（不每周期重建集合，避免行模板重实例化）</summary>
        private void SyncChannelReadings(IReadOnlyList<StationChannelReading> readings)
        {
            while (ChannelReadings.Count > readings.Count)
            {
                ChannelReadings.RemoveAt(ChannelReadings.Count - 1);
            }

            for (int i = 0; i < readings.Count; i++)
            {
                if (i >= ChannelReadings.Count)
                {
                    ChannelReadings.Add(new StationChannelReadingViewModel());
                }

                ChannelReadings[i].Update(readings[i].Label, readings[i].ValueText);
            }
        }

        #endregion

        #region 图表标题

        /// <summary>本工位硬件配置（按工位名匹配；工位配置缺失时为 null）</summary>
        private StationHardwareConfig? StationConfig
            => FindStationConfig(_configManager.ReadHardware().Stations, StationName);

        /// <summary>图表总标题（工位设置非空优先，否则使用界面语言默认值）</summary>
        public string ChartTitle => ResolveChartText(StationConfig?.ChartTitle, "STV_ChartTitle");

        /// <summary>图表 X 轴标题（工位设置非空优先；默认回退时拼接第 1 通道（X 主轴：编码器/角度）解析到的显示单位）</summary>
        public string ChartXAxisTitle => ResolveAxisTitle(StationConfig?.ChartXAxisTitle, "STV_ChartXAxis", 0);

        /// <summary>图表 Y 轴标题（工位设置非空优先；默认回退时拼接第 2 通道（Y 力值：模拟量/扭矩）解析到的显示单位）</summary>
        public string ChartYAxisTitle => ResolveAxisTitle(StationConfig?.ChartYAxisTitle, "STV_ChartYAxis", 1);

        /// <summary>无曲线时图表默认 X 轴最小值（工位设置，缺省 0）</summary>
        public double DefaultXMin => StationConfig?.DefaultXMin ?? 0;

        /// <summary>无曲线时图表默认 X 轴最大值（缺省 10）</summary>
        public double DefaultXMax => StationConfig?.DefaultXMax ?? 10;

        /// <summary>无曲线时图表默认 Y 轴最小值（缺省 0）</summary>
        public double DefaultYMin => StationConfig?.DefaultYMin ?? 0;

        /// <summary>无曲线时图表默认 Y 轴最大值（缺省 10）</summary>
        public double DefaultYMax => StationConfig?.DefaultYMax ?? 10;

        /// <summary>图表字体大小（工位设置，缺省 16）</summary>
        public double ChartFontSize => StationConfig?.ChartFontSize ?? 16;

        /// <summary>工位设置文本非空优先，否则回退界面语言资源</summary>
        private static string ResolveChartText(string? configured, string resourceKey)
            => string.IsNullOrWhiteSpace(configured) ? LanguageManager.Instance[resourceKey] : configured.Trim();

        /// <summary>
        /// 轴标题解析：用户自定义标题原样使用（可自带单位）；未配置时取界面语言默认标题，
        /// 并拼接该轴对应通道的显示单位（资源默认已去硬编码单位，运行时按工位通道动态拼接）。
        /// </summary>
        private string ResolveAxisTitle(string? configured, string resourceKey, int channelIndex)
        {
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return configured.Trim();
            }

            string baseTitle = LanguageManager.Instance[resourceKey];
            string? unit = ResolveChannelUnit(channelIndex);
            return string.IsNullOrEmpty(unit) ? baseTitle : $"{baseTitle}({unit})";
        }

        /// <summary>
        /// 解析工位第 N 个轴通道（0=X 主轴、1=Y 力值）的显示单位：按工位→其采集器→通道取用户覆盖优先，
        /// 回退插件声明默认单位。通道顺序与运行时绑定同源（<see cref="StationChannelResolver"/>：
        /// 编码器/角度在前、模拟量/扭矩在后），避免按描述符声明顺序把两轴单位拼反。
        /// </summary>
        private string? ResolveChannelUnit(int channelIndex)
        {
            StationHardwareConfig? config = StationConfig;
            if (config?.Channels is null)
            {
                return null;
            }

            CollectorConfig? collector = ResolveEffectiveCollector(config.CollectorName);
            ICollectorPluginDescriptor? descriptor = ResolveCollectorDescriptor(collector);

            // 历史配置可能仍按描述符顺序落地（C2A4 模拟量排在编码器前），先按角色规范化再取轴通道
            List<string> channels = descriptor is null
                ? [.. config.Channels]
                : StationChannelResolver.Resolve(config.Channels, descriptor.Channels);
            if (channelIndex < 0 || channelIndex >= channels.Count)
            {
                return null;
            }

            string channelId = channels[channelIndex];
            string? configuredUnit = collector is null
                ? null
                : _configManager.Peek<ChannelDisplayUnitSettings, string?>(u => u.GetValue(collector.Name, channelId));
            return string.IsNullOrWhiteSpace(configuredUnit)
                ? ResolvePluginDefaultUnit(descriptor, channelId)
                : configuredUnit;
        }

        /// <summary>按采集器实例名解析配置实例（名空回退首个；无匹配/无采集器返回 null）。</summary>
        private CollectorConfig? ResolveEffectiveCollector(string collectorName)
            => _configManager.Peek<CollectorSettings, CollectorConfig?>(s =>
            {
                List<CollectorConfig> collectors = s.Collectors ?? [];
                return string.IsNullOrWhiteSpace(collectorName)
                    ? (collectors.Count > 0 ? collectors[0] : null)
                    : collectors.FirstOrDefault(c => string.Equals(c.Name, collectorName, StringComparison.OrdinalIgnoreCase));
            });

        /// <summary>从已解析的插件描述符取通道声明的默认单位（无描述符/无匹配返回 null）。</summary>
        private static string? ResolvePluginDefaultUnit(ICollectorPluginDescriptor? descriptor, string channelId)
            => descriptor?.Channels
                .FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase))
                ?.DefaultUnit;

        /// <summary>按采集器类型取插件描述符（无采集器/无匹配返回 null）。</summary>
        private static ICollectorPluginDescriptor? ResolveCollectorDescriptor(CollectorConfig? collector)
            => collector is null
                ? null
                : BranchComposition.CollectorPlugins
                    .FirstOrDefault(d => string.Equals(d.TypeId, collector.TypeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>刷新图表标题、默认范围与字体大小（工位设置修改后返回首页、切换语言时由 View 调用）</summary>
        public void RefreshChartSettings()
        {
            this.RaisePropertyChanged(nameof(ChartTitle));
            this.RaisePropertyChanged(nameof(ChartXAxisTitle));
            this.RaisePropertyChanged(nameof(ChartYAxisTitle));
            this.RaisePropertyChanged(nameof(DefaultXMin));
            this.RaisePropertyChanged(nameof(DefaultXMax));
            this.RaisePropertyChanged(nameof(DefaultYMin));
            this.RaisePropertyChanged(nameof(DefaultYMax));
            this.RaisePropertyChanged(nameof(ChartFontSize));
        }

        #endregion

        #region 档案与条码

        /// <summary>可选测试档案名称列表（首项为空 = 无档案；档案变更时重建）</summary>
        public IReadOnlyList<string> Profiles => _profiles;

        private IReadOnlyList<string> _profiles = [string.Empty];

        private string _selectedProfile = string.Empty;
        public string SelectedProfile
        {
            get => _selectedProfile;
            set
            {
                // ComboBox 清空选中时会回写 null，归一为无档案（字段恒非 null）
                string profileName = value ?? string.Empty;
                string old = _selectedProfile;
                this.RaiseAndSetIfChanged(ref _selectedProfile, profileName);
                if (profileName == old)
                {
                    return;
                }

                // 切换档案（可为空 = 无档案）：写回上下文，
                // 完成状态与后续测试按新档案执行
                _context.ProfileName = profileName;
                _context.Profile = profileName.Length == 0
                    ? null
                    : _profileManager.GetProfile(profileName);

                // 记录本次选择（下次启动自动选中；选择无档案同样记录）
                PersistProfileSelection(profileName);

                // 档案应用后按新档案重建占位行（提前展示将要测试的项）
                RebuildPlaceholderItems();

                // 档案切换时向 PLC 下发一次运行参数
                // （无档案/档案缺失不下发，PLC 沿用上次参数）
                if (profileName.Length > 0)
                {
                    _ = PushRunParametersAsync();
                }
            }
        }

        /// <summary>
        /// 异步向 PLC 下发当前档案运行参数（档案切换/加载时调用一次，
        /// 对应旧程序档案选择触发的 LoadArchiveParams）。
        /// 档案实例缺失时静默跳过；PLC 未连接时不发起写入，仅 Growl 提醒下发失败；
        /// 写失败仅记录日志，不阻断 UI 操作。
        /// </summary>
        private async Task PushRunParametersAsync()
        {
            if (_context.Profile is null)
            {
                return;
            }

            // 未连接直接短路：避免向断开设备发起必然失败的写入
            if (_context.PlcClient?.IsConnected != true)
            {
                AppLogger.Warn($"工位 {StationName} PLC 未连接，档案 {_context.ProfileName} 运行参数下发失败", "Station", category: LogCategory.Device);
                ExecuteOnUIThread(() => _notification.Warning(LanguageManager.Instance["STV_PlcNotConnectedPushFailed"]));
                return;
            }

            try
            {
                await _context.PushRunParametersAsync().ConfigureAwait(false);
                AppLogger.Info($"工位 {StationName} 档案 {_context.ProfileName} 运行参数已下发 PLC", "Station", category: LogCategory.Device);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {StationName} 档案运行参数下发 PLC 失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }
        }

        /// <summary>
        /// 通过配置系统记录工位上一次选择的档案（写入 StationSettings.Stations 工位段，
        /// 应用程序启动时自动选中）
        /// </summary>
        private void PersistProfileSelection(string profileName)
        {
            try
            {
                _configManager.Update<StationSettings>(station =>
                {
                    // 按工位名定位配置项（缺失时补建），不依赖列表顺序
                    StationHardwareConfig? stationConfig = FindStationConfig(station.Stations, StationName);
                    if (stationConfig is null)
                    {
                        stationConfig = new StationHardwareConfig { StationName = StationName };
                        station.Stations.Add(stationConfig);
                    }
                    stationConfig.ProfileName = profileName;
                });
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {StationName} 档案选择持久化失败：{ex.Message}", ex, "Station", category: LogCategory.Config);
            }
        }

        private string _manualBarcode = string.Empty;

        /// <summary>手动输入的二维码/条码</summary>
        public string ManualBarcode
        {
            get => _manualBarcode;
            set => this.RaiseAndSetIfChanged(ref _manualBarcode, value);
        }

        /// <summary>确认条码命令（写入挂起条码并自动进入序列号校验）</summary>
        public ReactiveCommand<RxVoid, RxVoid> ConfirmBarcodeCommand { get; }

        /// <summary>清空条码输入命令</summary>
        public ReactiveCommand<RxVoid, RxVoid> ClearBarcodeCommand { get; }

        private void ConfirmBarcode()
        {
            string barcode = ManualBarcode?.Trim() ?? string.Empty;
            if (barcode.Length == 0)
            {
                // 空序列号：时间戳兜底（与老程序完成状态同格式）；
                // 输入框保持为空，序列号由测试信息卡片显示
                barcode = DateTime.Now.ToString("yyyyMMddHHmmssfff");
            }

            // 提交序列号：空闲发起校验；校验期（含校验已过、等 PLC 采集标志 11）重复设置用新码覆盖旧码；
            // 清零检查及以后属锁窗（机构已动），覆盖被拒（联动由模块实现）
            // 先标记手动码：开自动扫码时不得再触发扫码枪，也不得用扫码结果覆盖本码
            _scanManager.NotifyManualSerialSubmitted(StationName);
            _ = _context.SubmitSerialNumberAsync(barcode);
        }

        /// <summary>
        /// 清空：除输入框外同时丢弃挂起条码并清除已设置序列号；
        /// 仍在校验窗口（含等 PLC 采集标志 11）时回退待机状态，机构已动则不阻断仅清理输入面
        /// </summary>
        private void ClearBarcode()
        {
            ManualBarcode = string.Empty;
            _ = _context.ClearSerialNumberAndResetAsync();
        }

        #endregion

        #region 工位识别码操作

        /// <summary>读取本工位已持久化的识别码（配置缺失时返回空串）</summary>
        private string LoadIdentifyCode()
        {
            try
            {
                return StationConfig?.StationIdentifyCode ?? string.Empty;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {StationName} 读取工位识别码失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
                return string.Empty;
            }
        }

        /// <summary>按识别码生成展示二维码（识别码为空或生成失败返回 null）</summary>
        private BitmapSource? CreateQRCodeImage(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
            {
                return null;
            }

            try
            {
                return QRCodeHelper.Generate(code, QRCodeDisplaySize, QRCodeDisplaySize);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {StationName} 生成工位识别码二维码失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
                return null;
            }
        }

        /// <summary>
        /// 按工位名查找硬件配置项（忽略大小写；工位列表来自并发字典枚举，
        /// 顺序与配置列表不保证一致，不能按索引对位）
        /// </summary>
        private static StationHardwareConfig? FindStationConfig(
            IReadOnlyList<StationHardwareConfig> stations, string stationName)
            => stations.FirstOrDefault(s =>
                string.Equals(s.StationName, stationName, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 刷新工位识别码区域状态：仅当本工位绑定的扫码枪被多个工位共用（重复绑定）
        /// 且该枪取码方式为"工位识别码切换"时区域可见（多工位需先扫工位码路由）；
        /// 绑定枪目标指向本工位时显示选中图案替代二维码（防重复扫描并标示选中工位）；
        /// 一对一绑定/未绑定时直接按绑定枪取码，无需展示。
        /// </summary>
        public void RefreshIdentifyCodeVisibility()
        {
            bool canShow = false;
            HardwareSettings hardware = _configManager.ReadHardware();
            if (hardware.Stations is { } stations)
            {
                string scannerName = FindStationConfig(stations, StationName)?.ScannerName ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(scannerName))
                {
                    int boundCount = stations.Count(s =>
                        string.Equals(s.ScannerName, scannerName, StringComparison.OrdinalIgnoreCase));
                    ScanInstanceConfig? scanner = hardware.Scanners.FirstOrDefault(s =>
                        string.Equals(s.Name, scannerName, StringComparison.OrdinalIgnoreCase));
                    canShow = boundCount > 1 && scanner?.CodeRoutingMode == ScanCodeRoutingMode.IdentifySwitch;
                }
            }

            // 选中态 = 区域可见且绑定枪目标指向本工位：二维码被选中图案替代（防重复扫描）
            bool selected = canShow && _scanManager.IsStationSelected(StationName);
            IsIdentifyCodeAreaVisible = canShow;
            IsStationSelected = selected;
            ShowIdentifyCode = canShow && !selected;
        }

        /// <summary>
        /// 点击选择本工位：将绑定扫码枪的目标切换为本工位（等同扫描本工位识别码），
        /// 成功后区域显示选中图案（防重复扫描并标示选中工位），由目标变化事件联动刷新。
        /// </summary>
        private void SelectStation()
        {
            // 仅切换扫码枪目标；选中态已由区域绿色对勾作视觉反馈，不再弹 Toast（对勾即提示，避免冗余打扰）。
            _scanManager.SelectStation(StationName);
        }

        /// <summary>扫码枪目标工位变化（扫描工位码/点击选择/清除）：刷新工位码区域状态</summary>
        private void OnScanTargetChanged(object? sender, EventArgs e)
            => ExecuteOnUIThread(RefreshIdentifyCodeVisibility);

        /// <summary>自动扫码触发超时：匹配本工位时提示（事件在触发任务线程，需切 UI 线程）</summary>
        private void OnAutoScanTimeout(object? sender, AutoScanTimeoutEventArgs e)
        {
            if (!string.Equals(e.StationName, StationName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ExecuteOnUIThread(() => _notification.Warning(
                $"{StationName} {LanguageManager.Instance["SSM_AutoScanTimeout"]}"));
        }

        /// <summary>
        /// 刷新工位识别码：确认后重新生成（旧程序同款格式 &gt;!`GUID`!&lt;），
        /// 持久化到工位段 StationSettings 并即时重建扫码枪路由（新码立即生效）。
        /// </summary>
        private void RefreshIdentifyCode()
        {
            MessageBoxResult result = AppFramework.UI.Controls.AntMessageBox.Show(
                LanguageManager.Instance["STV_QRCodeRefreshConfirm"],
                LanguageManager.Instance["STV_QRCodeRefreshConfirmTitle"],
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes && result != MessageBoxResult.OK)
            {
                return;
            }

            try
            {
                string code = StationIdentifyCode.Create();
                _configManager.Update<StationSettings>(station =>
                {
                    // 按工位名定位配置项（缺失时补建），不依赖列表顺序
                    StationHardwareConfig? stationConfig = FindStationConfig(station.Stations, StationName);
                    if (stationConfig is null)
                    {
                        stationConfig = new StationHardwareConfig { StationName = StationName };
                        station.Stations.Add(stationConfig);
                    }
                    stationConfig.StationIdentifyCode = code;
                });

                // 扫码路由即时重建（新码立即生效；旧码由 ScanManager 保留格式过滤丢弃）
                _scanManager.UpdateRouting(ScanRoutingTable.From(_configManager.ReadHardware()));

                // 刷新后取消本工位选中（对齐旧程序：需用新码重新选择）
                _scanManager.ClearStationTarget(StationName);

                IdentifyCode = code;
                QRCodeImage = CreateQRCodeImage(code);
                AppLogger.Info($"工位 {StationName} 工位识别码已刷新", "Station", category: LogCategory.Device);
                _notification.Success(LanguageManager.Instance["STV_QRCodeRefreshDone"]);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {StationName} 工位识别码刷新失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
                _notification.Error(string.Format(LanguageManager.Instance["STV_QRCodeRefreshFailed"], ex.Message));
            }
        }

        /// <summary>
        /// 导出工位识别码图片（500×500 二维码 + 工位号标题条，与旧程序"另存为图片"一致；
        /// 支持 png/bmp/jpg/jpeg）
        /// </summary>
        private void ExportIdentifyCodeImage()
        {
            if (string.IsNullOrWhiteSpace(_identifyCode))
            {
                return;
            }

            Microsoft.Win32.SaveFileDialog dialog = new()
            {
                Title = LanguageManager.Instance["STV_QRCodeSaveDialogTitle"],
                Filter = "PNG图片(*.png)|*.png|bmp图片(*.bmp)|*.bmp|jpg图片(*.jpg)|*.jpg|jpeg图片(*.jpeg)|*.jpeg",
                DefaultExt = ".png",
                AddExtension = true,
                FilterIndex = 1,
                FileName = string.Format(LanguageManager.Instance["STV_QRCodeFileName"], StationNumber, DateTime.Now.ToString("yyyyMMddHHmmss")) + ".png",
            };
            if (dialog.ShowDialog() != true)
            {
                return;
            }

            try
            {
                BitmapSource qrCode = QRCodeHelper.Generate(_identifyCode, QRCodeHelper.ExportSize, QRCodeHelper.ExportSize);
                BitmapSource image = QRCodeHelper.ComposeExportImage(qrCode, string.Format(LanguageManager.Instance["STV_QRCodeTitle"], StationNumber));
                QRCodeHelper.Save(image, dialog.FileName);
                AppLogger.Info($"工位 {StationName} 工位识别码图片已导出：{dialog.FileName}", "Station", category: LogCategory.Device);
                _notification.Success(LanguageManager.Instance["STV_QRCodeExportDone"]);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {StationName} 工位识别码图片导出失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
                _notification.Error(LanguageManager.Instance["STV_QRCodeExportFailed"]);
            }
        }

        #endregion

        #region 测试项结果

        /// <summary>测试项结果集合（完成状态填充）</summary>
        public ObservableCollection<TestItemResultViewModel> TestItems { get; } = [];

        /// <summary>结果就绪（Completed 填充 TestItems 后触发，UI 线程；View 据此标注图表 Marker）</summary>
        public event EventHandler? ResultsReady;

        /// <summary>图表清空信号（回到 Wait 就绪状态时触发，UI 线程）</summary>
        public event EventHandler? ChartReset;

        /// <summary>
        /// 图表截图提供者（数据持久化保存用；View 在挂载时注入，返回 PNG 字节；未注册或失败返回 null）
        /// </summary>
        public Func<byte[]?>? ChartImageProvider { get; set; }

        /// <summary>
        /// 工位面板截图提供者（数据持久化保存用；View 在挂载时注入，返回 PNG 字节；未注册或失败返回 null）
        /// </summary>
        public Func<byte[]?>? PanelImageProvider { get; set; }

        private bool? _overallIsOk;

        /// <summary>总结果（本轮整体 OK/NG；未测试为 null → 文本显示 "-"）</summary>
        public bool? OverallIsOk
        {
            get => _overallIsOk;
            private set => this.RaiseAndSetIfChanged(ref _overallIsOk, value);
        }

        private string? _overallLevel;

        /// <summary>总等级（优先级大于 0 的最高排序号输出项的等级；未测试或不参与总等级排序为 null）</summary>
        public string? OverallLevel
        {
            get => _overallLevel;
            private set => this.RaiseAndSetIfChanged(ref _overallLevel, value);
        }

        /// <summary>总结果文本（未测试 "N/A"；恒显常量 OK/NG，与语言设置无关）</summary>
        public string OverallResultText => OverallIsOk switch
        {
            null => "N/A",
            true => "OK",
            false => "NG"
        };

        #endregion

        #region 总等级/总结果色块画刷

        // 每轮结果到达时在 UI 线程计算一次并 Freeze（避免 XAML 转换器/多 DataTrigger 高频重算）；
        // 主题切换不重算，下一轮自然取新色（与结果文本重算节奏一致）

        private MediaBrush _overallResultBackgroundBrush = MediaBrushes.Transparent;

        /// <summary>总结果色块背景（OK=SuccessBrush，NG=DangerBrush，未测试=透明）</summary>
        public MediaBrush OverallResultBackgroundBrush
        {
            get => _overallResultBackgroundBrush;
            private set => this.RaiseAndSetIfChanged(ref _overallResultBackgroundBrush, value);
        }

        private MediaBrush _overallLevelBackgroundBrush = MediaBrushes.Transparent;

        /// <summary>总等级色块背景（命中分级 BackgroundColor；未配置/解析失败=透明）</summary>
        public MediaBrush OverallLevelBackgroundBrush
        {
            get => _overallLevelBackgroundBrush;
            private set => this.RaiseAndSetIfChanged(ref _overallLevelBackgroundBrush, value);
        }

        private MediaBrush _overallLevelTextBrush = MediaBrushes.Transparent;

        /// <summary>总等级色块文字色（命中分级 Color；未配置/解析失败=PrimaryTextBrush）</summary>
        public MediaBrush OverallLevelTextBrush
        {
            get => _overallLevelTextBrush;
            private set => this.RaiseAndSetIfChanged(ref _overallLevelTextBrush, value);
        }

        /// <summary>总等级色块显示文本（未测试/无等级 "-"）</summary>
        public string OverallLevelDisplayText => string.IsNullOrEmpty(OverallLevel) ? "-" : OverallLevel;

        private bool _hasOverallLevel;

        /// <summary>
        /// 本轮是否预留总等级区域（由输出管理的「总等级来源」决定：来源项存在且启用未隐藏）：
        /// true = 色块区上下两等分矩形（上总结果、下总等级），
        /// false = 总结果色块整块占满（输出管理未指定总等级来源，或来源项已禁用/隐藏）
        /// </summary>
        public bool HasOverallLevel
        {
            get => _hasOverallLevel;
            private set => this.RaiseAndSetIfChanged(ref _hasOverallLevel, value);
        }

        /// <summary>
        /// 从应用主题资源取画刷（资源缺失回退透明）。
        /// 直接返回资源字典中的实例（而非快照副本）：该实例的 Color 挂有 DynamicResource，
        /// 主题切换时自动更新，绑定到它的前景色也会跟随变化。
        /// </summary>
        internal static MediaBrush ThemeBrush(string resourceKey)
        {
            if (WpfApplication.Current.TryFindResource(resourceKey) is MediaBrush themeBrush)
            {
                return themeBrush;
            }

            return MediaBrushes.Transparent;
        }

        /// <summary>解析 "#RRGGBB" 为冻结画刷（空/非法返回 null，由调用方回退）</summary>
        internal static MediaBrush? ParseColorBrush(string? colorText)
        {
            if (string.IsNullOrWhiteSpace(colorText))
            {
                return null;
            }

            try
            {
                if (MediaColorConverter.ConvertFromString(colorText.Trim()) is MediaColor mediaColor)
                {
                    MediaSolidColorBrush brush = new(mediaColor);
                    brush.Freeze();
                    return brush;
                }
            }
            catch (FormatException)
            {
                // 非法颜色串回退 null
            }

            return null;
        }

        #endregion

        #region 测试信息（信息卡片）

        private string _currentSerialText = "-";

        /// <summary>本轮序列号（序列号校验通过后显示；新一轮去程启动清空）</summary>
        public string CurrentSerialText
        {
            get => _currentSerialText;
            private set => this.RaiseAndSetIfChanged(ref _currentSerialText, value);
        }

        private string _infoSequenceText = "-";

        /// <summary>序号（本轮序列号实际分配的落盘目录序号，与目录后缀 SN(n) 一致；无序列号或未开实时存盘为 "-"）</summary>
        public string InfoSequenceText
        {
            get => _infoSequenceText;
            private set => this.RaiseAndSetIfChanged(ref _infoSequenceText, value);
        }

        /// <summary>重号预检令牌（仅采纳最新一次请求的结果，避免旧扫描覆盖）</summary>
        private int _repeatCheckToken;

        /// <summary>序列号变更回调（状态机后台轮询线程触发）：切回 UI 线程刷新信息卡片并重号预检</summary>
        private void OnSerialNumberChanged(object? sender, EventArgs e)
            => ExecuteOnUIThread(RefreshSerialInfo);

        /// <summary>
        /// 刷新本轮序列号与序号：序号取实际将分配的落盘目录序号（首次 1、重号依次 +1），
        /// 无序列号或未开实时存盘（不会创建目录，无序号可言）时显示 "-"；
        /// 目录扫描在后台线程，异常静默（不影响测试流程）。
        /// </summary>
        private void RefreshSerialInfo()
        {
            string serial = _context.StationCode;
            CurrentSerialText = string.IsNullOrEmpty(serial) ? "-" : serial;

            int token = ++_repeatCheckToken;
            if (serial.Length == 0 || !_configManager.Get<SoftwareSettings>().EnableRealtimeSave)
            {
                // 未开始或未开实时存盘（无落盘目录可扫）：不显示序号
                InfoSequenceText = "-";
                return;
            }

            // 存盘根目录可能含 %APPROOT% 占位符（默认 %APPROOT%\Data\Payload）：重号预检拿它拼目录名之前必须先展开，
            // 否则占位符会被当成一级相对目录名，预检结果与真实落盘目录不一致。
            string rootPath = AppPathPlaceholder.Resolve(_configManager.Get<SoftwareSettings>().SaveFilePath);
            string archiveName = _context.ProfileName ?? string.Empty;
            int stationNumber = StationNumber;
            _ = Task.Run(async () =>
            {
                try
                {
                    string resolved = await Task.Run(() =>
                        TestDataFileWriter.ResolveRunDirectoryName(rootPath, archiveName, stationNumber, serial, DateTime.Now));
                    if (token != _repeatCheckToken)
                    {
                        return;
                    }

                    ExecuteOnUIThread(() =>
                    {
                        // 直接显示实际分配的序号（重号预检发现目录已存在时即为 2/3…，与落盘目录后缀一致，不再另加文字提示）
                        InfoSequenceText = ResolveSequenceOrdinal(resolved, serial);
                    });
                }
                catch
                {
                    // 预检失败静默（路径不存在/枚举异常），不打断测试流程
                }
            });
        }

        /// <summary>将分配的目录名换算为 1 起重号序号：裸名=1，SN(n)=n+1</summary>
        private static string ResolveSequenceOrdinal(string resolvedDirectoryName, string serial)
        {
            if (string.IsNullOrEmpty(resolvedDirectoryName) || resolvedDirectoryName == SanitizeSerial(serial))
            {
                return "1";
            }

            int open = resolvedDirectoryName.LastIndexOf('(');
            int close = resolvedDirectoryName.LastIndexOf(')');
            if (open >= 0 && close > open
                && int.TryParse(resolvedDirectoryName.AsSpan(open + 1, close - open - 1),
                    NumberStyles.None, CultureInfo.InvariantCulture, out int index))
            {
                return (index + 1).ToString(CultureInfo.InvariantCulture);
            }

            return "1";
        }

        /// <summary>与 TestDataFileWriter 目录名清洗同口径的比较基准（仅去首尾空白与非法字符）</summary>
        private static string SanitizeSerial(string serial)
        {
            string cleaned = serial.Trim();
            foreach (char invalid in Path.GetInvalidFileNameChars())
            {
                cleaned = cleaned.Replace(invalid, '_');
            }
            return cleaned;
        }

        #endregion

        /// <summary>
        /// F1-①：状态机事件处理异常进入 Error 时的 UI 告警（粘滞卡片，仅人工确认/关闭）。
        /// 日志留痕已由 StateMachine.RaiseFault 完成，本处只负责面向操作员的告警。
        /// </summary>
        private void OnStateMachineFaulted(object? sender, StateMachineFaultedEventArgs e)
        {
            string stateText = string.IsNullOrEmpty(e.State) ? "启动初始状态" : e.State;
            ExecuteOnUIThread(() =>
            {
                _notification.RaiseCard(
                    key: $"FSM_FAULT|{StationName}|{e.UtcTimestamp:yyyyMMddHHmmss}",
                    level: AppMessageLevel.Error,
                    title: StationName,
                    message: $"状态机在 '{stateText}' 处理异常，已进入错误状态：{e.Exception.Message}",
                    ack: true,
                    sticky: true);
            });
        }

        private void OnStateChanged(object? sender, string state)
        {
            ExecuteOnUIThread(() =>
            {
                _currentStateName = state;
                this.RaisePropertyChanged(nameof(StateText));
                this.RaisePropertyChanged(nameof(CurrentStateName));
                this.RaisePropertyChanged(nameof(IsTesting));

                // 按模块映射的通用阶段联动（主页不认识具体状态常量）
                switch (_context.GetPhase(state))
                {
                    case RuntimePhase.BarcodeCheck:
                        // 序列号校验阶段进入：刷新本轮序列号显示并重号预检
                        RefreshSerialInfo();
                        break;

                    case RuntimePhase.Completed:
                        ApplyResult();
                        ResultsReady?.Invoke(this, EventArgs.Empty);
                        if (!_context.HandlesResultPersistence)
                        {
                            _ = CaptureAndSaveAsync();
                        }
                        break;

                    case RuntimePhase.RunForward:
                        // 下一轮去程启动才清空上一轮：按当前档案重建占位行并重置图表
                        // （测试结果与输出曲线保留到下一轮测试真正开始，等待状态不清空）
                        RebuildPlaceholderItems();
                        ChartReset?.Invoke(this, EventArgs.Empty);
                        break;
                }
            });
        }

        /// <summary>
        /// 采集截图并保存本次测试结果（数据链执行结果 → DB 总保存 + 开关控制的文件落盘）。
        /// 截图条件：任一持久化节点勾选「保存工位截图」；图表截图 SavePng 独立渲染即时可取，
        /// 面板截图延迟 300ms 等待图表重绘（对标老程序延时截图）。
        /// 全链路异常隔离，不打断测试流程。
        /// </summary>
        private async Task CaptureAndSaveAsync()
        {
            try
            {
                GraphExecutionResult? result = _context.CurrentResult;
                bool needScreenshot = result?.PersistenceRequests.Any(request => request.SaveScreenshot) == true;

                byte[]? chartPng = null;
                byte[]? panelPng = null;
                if (needScreenshot)
                {
                    // 图表截图：含 Marker 的独立渲染，立即取
                    chartPng = TryCapture(ChartImageProvider, "图表");

                    // 面板截图：等待图表重绘完成后再截取
                    await Task.Delay(300);
                    panelPng = TryCapture(PanelImageProvider, "工位面板");
                }

                TestResultPersistenceContext persistenceContext = new()
                {
                    StationNumber = StationNumber,
                    StationName = StationName,
                    SerialNumber = _context.StationCode,
                    ArchiveName = _context.ProfileName,
                    StartedAt = _context.TestStartedAt,
                    FinishedAt = _context.TestFinishedAt,
                    ExecutionResult = result,
                    ChartPng = chartPng,
                    PanelPng = panelPng,
                    ModuleId = _context.ModuleId,
                    OperatorName = _sysSharedResources.NowLoginUser?.UserName ?? string.Empty,
                    // 档案「浮点数精度」开关：开启时保存/上传链路按此位数 Math.Round（关闭 = 原始精度）
                    SavedValueDecimalPlaces = _context.Profile?.EffectiveSavedValueDecimalPlaces
                };

                // 离开 UI 线程执行落库/落盘（服务内部全程异常隔离）；返回值仅用于上报，不抛
                PersistenceSaveResult saveResult = await Task.Run(() => _persistenceService.SaveAsync(persistenceContext));

                // 落盘失败 → 右下角粘滞卡片（非阻塞、不自动关闭），仅由确认/关闭叉移除
                if (saveResult.FileFailure is { } kind)
                {
                    string message = LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                        + (saveResult.FileMessage ?? FileSaveExceptionClassifier.LocalizedMessage(kind));
                    _notification.RaiseCard(
                        key: $"SAVE|{StationName}|{saveResult.SerialNumber}",
                        level: AppMessageLevel.Error,
                        title: StationName,
                        message: message,
                        ack: true,
                        sticky: true);
                }

                // C4: 入库失败 → 工位级告警（数据已进 Spool，等待自动补传）
                if (!saveResult.DatabaseSaved)
                {
                    _notification.RaiseCard(
                        key: $"DB_SAVE|{StationName}|{saveResult.SerialNumber}",
                        level: AppMessageLevel.Error,
                        title: StationName,
                        message: $"\u5165\u5e93\u5931\u8d25\uff0c\u6570\u636e\u5df2\u5199\u5165 Spool \u7b49\u5f85\u81ea\u52a8\u8865\u4f20 (SN={saveResult.SerialNumber ?? "\u65e0"})",
                        ack: true,
                        sticky: true);
                }

                // 阶段 E（E4）：落库成功后触发结果上传（保证上传内容一定已持久化）。
                // 需求2：先请模块产出上传编排（无贡献/异常 → null，装配器按全量装配，行为与改造前一致）。
                // fire-and-forget：调度器内部已逐通道异常隔离，绝不阻塞/影响测试与落库主链路。
                if (saveResult.DatabaseSaved && _uploadAssembler is not null && _uploadDispatcher is not null)
                {
                    UploadPlan? uploadPlan = result is null ? null : _uploadPlanProvider?.Build(persistenceContext, result);
                    TestResultUploadPayload? uploadPayload = _uploadAssembler.Assemble(persistenceContext, uploadPlan);
                    if (uploadPayload is not null)
                    {
                        ResultUploadDispatcher dispatcher = _uploadDispatcher;
                        _ = Task.Run(() => dispatcher.DispatchAsync(uploadPayload));
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {StationName} 测试数据保存失败：{ex.Message}", ex, "Station", category: LogCategory.Data);

                // 兜底：保存流程整体异常也按落盘失败归类上报粘滞卡片
                FileSaveFailureKind fallbackKind = FileSaveExceptionClassifier.Classify(ex);
                _notification.RaiseCard(
                    key: $"SAVE|{StationName}|{_context.StationCode}",
                    level: AppMessageLevel.Error,
                    title: StationName,
                    message: LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                        + FileSaveExceptionClassifier.LocalizedMessage(fallbackKind),
                    ack: true,
                    sticky: true);
            }
        }

        /// <summary>执行截图提供者（未注册或失败返回 null，仅记日志）</summary>
        private byte[]? TryCapture(Func<byte[]?>? provider, string name)
        {
            if (provider is null)
            {
                return null;
            }

            try
            {
                return provider();
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"工位 {StationName} {name}截图失败：{ex.Message}", category: LogCategory.Device);
                return null;
            }
        }

        private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == "item[]")
            {
                ExecuteOnUIThread(() =>
                {
                    this.RaisePropertyChanged(nameof(StateText));
                    this.RaisePropertyChanged(nameof(OverallResultText));
                    RefreshChartSettings();
                    foreach (TestItemResultViewModel item in TestItems)
                    {
                        item.RaiseResultTextChanged();
                    }
                });
            }
        }

        private void OnProfilesChanged(object? sender, EventArgs e)
        {
            ExecuteOnUIThread(RefreshProfiles);
        }

        /// <summary>
        /// PLC 连接状态变更：重连成功（进入 Connected）且已选档案时，
        /// 自动补发一次运行参数（弥补未连接期间失败的下发）。
        /// </summary>
        private void OnPlcStateChanged(object? sender, HardwareStateChangedEventArgs e)
        {
            if (e.NewState == HardwareConnectionState.Connected && _context.Profile is not null)
            {
                ExecuteOnUIThread(() => _ = PushRunParametersAsync());
            }
        }

        /// <summary>
        /// 重建档案下拉列表；当前选中档案已不存在时归一为无档案
        /// （走既有 setter：清上下文档案并持久化归无档案）；
        /// 档案仍存在时重载上下文档案实例（档案内容保存后即时生效）
        /// 并向 PLC 重下发一次参数；
        /// 非测试中均重建占位行（测试中不打扰；有保留结果时也重建，
        /// 保证档案编辑后主页测试项列表实时反映新档案结构）。
        /// </summary>
        private void RefreshProfiles()
        {
            List<string> profiles =
            [
                string.Empty,
                .. _profileManager.GetProfileNamesByModule(_context.ModuleId).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            ];

            if (_selectedProfile.Length > 0 && !profiles.Contains(_selectedProfile))
            {
                // 先归一选中项（setter 内写回上下文与持久化），再刷新列表
                SelectedProfile = string.Empty;
            }
            else if (_selectedProfile.Length > 0)
            {
                // 档案内容保存后内存缓存实例已整体替换，重载上下文引用
                _context.Profile = _profileManager.GetProfile(_selectedProfile);

                // 档案加载（内容保存后重载）时向 PLC 重新下发一次运行参数
                _ = PushRunParametersAsync();
            }

            _profiles = profiles;
            this.RaisePropertyChanged(nameof(Profiles));

            // 非测试中均重建占位行：档案内容变更后主页测试项列表应实时反映新结构，
            // 上一轮测试结果随重建清除（下一轮将按新档案执行）
            if (!IsTesting)
            {
                RebuildPlaceholderItems();
            }
        }

        /// <summary>
        /// 退订外部事件（状态机/语言管理器/档案管理器/扫码枪管理器/PLC 连接状态），
        /// 由宿主在重建工位列表前调用，防止事件泄漏。
        /// </summary>
        public void Dispose()
        {
            _context.StateMachine.StateChanged -= OnStateChanged;
            _context.StateMachine.Faulted -= OnStateMachineFaulted;
            _context.SerialNumberChanged -= OnSerialNumberChanged;
            LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
            _profileManager.ProfilesChanged -= OnProfilesChanged;
            _scanManager.TargetChanged -= OnScanTargetChanged;
            _scanManager.AutoScanTimeout -= OnAutoScanTimeout;
            if (_context.PlcClient is IHardwareDevice plcDevice)
            {
                plcDevice.StateChanged -= OnPlcStateChanged;
            }
        }

        /// <summary>按最近一次数据链图执行结果填充测试项集合与总结果（过滤结果列表隐藏项）</summary>
        private void ApplyResult()
        {
            TestItems.Clear();
            GraphExecutionResult? result = _context.CurrentResult;
            if (result is null)
            {
                return;
            }

            foreach (TestItemResult item in result.ItemResults)
            {
                if (item.IsHidden)
                {
                    continue;
                }

                TestItems.Add(new TestItemResultViewModel
                {
                    StepName = item.ItemName,
                    Value = item.Value,
                    StringValue = item.StringValue,
                    IsOk = !item.IsJudged || (item.IsSuccess && item.IsOk),
                    Level = item.Level,
                    Marker = item.Marker is { } point ? (point.X, point.Y) : null,
                    MarkerVisible = item.MarkerVisible,
                    MarkerShowLabel = item.MarkerShowLabel,
                    MarkerColor = item.MarkerColor,
                    MarkerLabelColor = item.MarkerLabelColor,
                    XLabel = item.XLabel,
                    YLabel = item.YLabel,
                    ValueLabel = item.ValueLabel,
                    XValue = item.XValue,
                    YValue = item.YValue,
                    OutputAxis = item.OutputAxis,
                    IsJudged = item.IsJudged,
                    LevelTextColor = item.LevelTextColor,
                    LevelBackgroundColor = item.LevelBackgroundColor,
                });
            }

            // 总结果/总等级 + 色块画刷（每轮一次计算，UI 线程取当前主题色快照）
            // 所有可见测试项均未判定时，总结果显示 N/A（null）而非 OK，
            // 防止引擎对未判定项 IsOk 默认 true 导致全 N/A 却报 OK 的假正果。
            bool anyActuallyJudged = result.ItemResults.Any(i => !i.IsHidden && i.IsJudged);
            OverallIsOk = anyActuallyJudged ? result.OverallOk : null;
            OverallLevel = result.OverallLevel;
            OverallResultBackgroundBrush = OverallIsOk switch
            {
                true => ThemeBrush("SuccessBrush"),
                false => ThemeBrush("DangerBrush"),
                null => MediaBrushes.Transparent
            };
            OverallLevelBackgroundBrush = ParseColorBrush(result.OverallLevelBackgroundColor) ?? MediaBrushes.Transparent;
            OverallLevelTextBrush = ParseColorBrush(result.OverallLevelTextColor) ?? ThemeBrush("PrimaryTextBrush");
            this.RaisePropertyChanged(nameof(OverallLevelDisplayText));
            // 总结果文本是随 OverallIsOk 计算的派生只读属性，必须显式通知，否则文字不随色块刷新
            this.RaisePropertyChanged(nameof(OverallResultText));
        }

        /// <summary>
        /// 按当前档案的输出节点重建占位行（档案应用/回到等待状态时）：
        /// 占位行 IsTested=false，数值/结果/等级均显示 "-"，提前告知操作者将要测试的项。
        /// </summary>
        private void RebuildPlaceholderItems()
        {
            TestItems.Clear();
            OverallIsOk = null;
            OverallLevel = null;

            // 色块与新轮信息复位（未测试：透明底 + "-"）
            OverallResultBackgroundBrush = MediaBrushes.Transparent;
            OverallLevelBackgroundBrush = MediaBrushes.Transparent;
            OverallLevelTextBrush = MediaBrushes.Transparent;
            this.RaisePropertyChanged(nameof(OverallLevelDisplayText));
            // 总结果/总等级文字是派生只读属性，复位后必须显式通知，否则色块清空了旧轮文字仍残留
            this.RaisePropertyChanged(nameof(OverallResultText));

            // 序列号显示随本轮上下文重建：新一轮校验通过的保留显示，空轮才回 "-"
            RefreshSerialInfo();
            _repeatCheckToken++;

            if (_context.Profile?.DataGraph is not { } graph)
            {
                HasOverallLevel = false;
                return;
            }

            // 可见输出项（占位行与总等级占位判定共用同一筛选口径）
            GraphNode[] outputNodes = [.. graph.Nodes.Where(n =>
                n is not null && n.Kind == NodeKind.Output && n.Enabled && !n.IsHidden)];

            // 总等级区域是否占位由输出管理的「总等级来源」决定（来源项须启用且未隐藏），而非本轮结果：
            // 未测试时就预留上下两块（等级块显示 "-"），避免测试结果到达前后布局跳变
            HasOverallLevel = outputNodes.Any(n => string.Equals(n.Id, graph.OverallLevelSourceId, StringComparison.Ordinal));

            // 与执行结果同序：占位行按输出项排序号升序展示（同号保持定义顺序）
            foreach (GraphNode node in outputNodes.OrderBy(n => n.SortNumber))
            {
                TestItems.Add(new TestItemResultViewModel
                {
                    StepName = node.Name,
                    IsTested = false,
                    XLabel = node.XLabel,
                    YLabel = node.YLabel,
                    ValueLabel = node.ValueLabel,
                });
            }
        }
    }

    /// <summary>
    /// 顶栏实时通道读数卡片的一行（标签 + 值）：标签为通道显示名（模块已本地化），
    /// 值为含显示单位的已格式化读数（无数据为 "--"）；就地更新，不重建行。
    /// </summary>
    public class StationChannelReadingViewModel : ViewModelBase
    {
        private string _label = string.Empty;
        private string _valueText = "--";

        /// <summary>通道显示名（采集器自定义名优先，插件本地化默认名兜底）</summary>
        public string Label
        {
            get => _label;
            private set => this.RaiseAndSetIfChanged(ref _label, value);
        }

        /// <summary>读数文本（含显示单位；无数据为 "--"）</summary>
        public string ValueText
        {
            get => _valueText;
            private set => this.RaiseAndSetIfChanged(ref _valueText, value);
        }

        /// <summary>刷新一行读数（值未变时不触发通知）</summary>
        internal void Update(string label, string valueText)
        {
            Label = label;
            ValueText = valueText;
        }
    }

    /// <summary>
    /// 单个测试项结果（工位页面底部测试项列表行）。
    /// 点输出（输出轴非 None）按输出轴显示 X 行/Y 行命名数值（补偿后），值输出显示单行；
    /// 未判定成功项（IsJudged=false）结果列显示 "N/A"（浅灰底徽标），
    /// 当所有可见项均未判定时总结果亦显示 "N/A"（而非 OK）；
    /// 占位行（IsTested=false）数值/结果/等级均显示 "N/A"（浅灰底徽标）。
    /// 带 Marker 的项可标注在图表曲线上，标点/文字显隐与颜色均来自数据链输出节点配置，
    /// 由测试前编辑的档案预先决定，运行时不可更改（颜色未配置时按 OK/NG 自动着色，文字色未配置时跟随标点色）。
    /// </summary>
    public class TestItemResultViewModel : ViewModelBase
    {
        /// <summary>测试项名称（输出节点名）</summary>
        public string StepName { get; init; } = string.Empty;

        /// <summary>是否已完成本轮测试（占位行为 false：数值/结果/等级显示 "-"）</summary>
        public bool IsTested { get; init; } = true;

        /// <summary>补偿后的主输出值；失败或无值时为 null</summary>
        public double? Value { get; init; }

        /// <summary>字符串型测试项的原始结果（如旋向/霍尔的 true/false）</summary>
        public string? StringValue { get; init; }

        /// <summary>点输出 X 补偿后值（输出轴包含 X 时有值）</summary>
        public double? XValue { get; init; }

        /// <summary>点输出 Y 补偿后值（输出轴包含 Y 时有值）</summary>
        public double? YValue { get; init; }

        /// <summary>输出轴（None=非点输出；X/Y=仅该轴输出；XAndY=两轴输出）</summary>
        public OutputAxis OutputAxis { get; init; }

        /// <summary>是否已判定（false=未判定成功项：结果列显示 "-"）</summary>
        public bool IsJudged { get; init; }

        /// <summary>点输出 X 命名（空 → 显示 "X"）</summary>
        public string? XLabel { get; init; }

        /// <summary>点输出 Y 命名（空 → 显示 "Y"）</summary>
        public string? YLabel { get; init; }

        /// <summary>值输出命名（空 → 显示本地化"数值"）</summary>
        public string? ValueLabel { get; init; }

        /// <summary>范围判定结果</summary>
        public bool IsOk { get; init; }

        /// <summary>命中的分级名称</summary>
        public string? Level { get; init; }

        /// <summary>命中分级的文字颜色（"#RRGGBB"；未命中/未测试为 null）</summary>
        public string? LevelTextColor { get; init; }

        /// <summary>命中分级的背景颜色（"#RRGGBB"；未配置为空）</summary>
        public string? LevelBackgroundColor { get; init; }

        /// <summary>等级列显示文本（未测试/未命中 "-"）</summary>
        public string LevelDisplayText => IsTested && !string.IsNullOrEmpty(Level) ? Level : "-";

        /// <summary>等级迷你色块背景（未配置/未测试=透明；非法串回退透明）</summary>
        public MediaBrush LevelBackgroundBrush => ParseColorBrushStatic(LevelBackgroundColor) ?? MediaBrushes.Transparent;

        /// <summary>等级迷你色块文字色（未配置/未测试=PrimaryTextBrush，跟随主题）</summary>
        public MediaBrush LevelTextBrush => ParseColorBrushStatic(LevelTextColor) ?? ThemeBrushStatic("PrimaryTextBrush");

        /// <summary>
        /// 结果列文字前景色（直接显示纯文字颜色，不使用徽标）。
        /// <list type="bullet">
        /// <item>OK（已判定且通过）= SuccessBrush（绿色）</item>
        /// <item>NG（未通过）= DangerBrush（红色）</item>
        /// <item>N/A（未测试 / 未判定）= TextTertiaryBrush（灰色）</item>
        /// </list>
        /// </summary>
        public MediaBrush ResultForegroundBrush
        {
            get
            {
                if (!IsTested)
                {
                    return ThemeBrushStatic("TextTertiaryBrush");
                }

                if (IsOk && IsJudged)
                {
                    return ThemeBrushStatic("SuccessBrush");
                }

                if (!IsOk)
                {
                    return ThemeBrushStatic("DangerBrush");
                }

                // IsOk=true 但未判定（IsJudged=false）：灰色 N/A
                return ThemeBrushStatic("TextTertiaryBrush");
            }
        }

        /// <summary>曲线上标注坐标（上游算法输出的点，无点则为 null）</summary>
        public (double X, double Y)? Marker { get; init; }

        /// <summary>图表标点显示（数据链输出节点配置；false=不显示标点）</summary>
        public bool MarkerVisible { get; init; } = true;

        /// <summary>图表标注是否显示文字（数据链输出节点配置；false=仅显示标点）</summary>
        public bool MarkerShowLabel { get; init; } = true;

        /// <summary>图表标点颜色（"#RRGGBB"；空 → 按判定结果自动 OK 绿/NG 红）</summary>
        public string? MarkerColor { get; init; }

        /// <summary>图表标注文字颜色（"#RRGGBB"；空 → 跟随标点颜色）</summary>
        public string? MarkerLabelColor { get; init; }

        /// <summary>是否为点输出（输出轴非 None；数值列按输出轴显示 X/Y 行）</summary>
        public bool IsPointOutput => OutputAxis != OutputAxis.None;

        /// <summary>是否为值输出（非点输出，数值列显示单行）</summary>
        public bool IsValueOutput => OutputAxis == OutputAxis.None;

        /// <summary>X 行显示（输出轴包含 X）</summary>
        public bool ShowXRow => OutputAxis is OutputAxis.X or OutputAxis.XAndY;

        /// <summary>Y 行显示（输出轴包含 Y）</summary>
        public bool ShowYRow => OutputAxis is OutputAxis.Y or OutputAxis.XAndY;

        /// <summary>点输出 X 行显示文本（"标签: 值"；未测试"-"；仅取补偿后 XValue）</summary>
        public string XText
        {
            get
            {
                if (!IsTested)
                {
                    return "-";
                }

                return XValue.HasValue
                    ? $"{XLabel ?? "X"}: {XValue.Value.ToString("F3", CultureInfo.InvariantCulture)}"
                    : "-";
            }
        }

        /// <summary>点输出 Y 行显示文本（"标签: 值"；未测试"-"；仅取补偿后 YValue）</summary>
        public string YText
        {
            get
            {
                if (!IsTested)
                {
                    return "-";
                }

                return YValue.HasValue
                    ? $"{YLabel ?? "Y"}: {YValue.Value.ToString("F3", CultureInfo.InvariantCulture)}"
                    : "-";
            }
        }

        /// <summary>数值显示文本（点输出取 X 行文本；值输出为 "标签: 值"；未测试 "-"）</summary>
        public string ValueText
        {
            get
            {
                if (!IsTested)
                {
                    return "-";
                }

                if (IsPointOutput)
                {
                    return XText;
                }

                if (Value.HasValue)
                {
                    return $"{ValueLabel ?? LanguageManager.Instance["STV_Value"]}: {Value.Value.ToString("F3", CultureInfo.InvariantCulture)}";
                }

                if (!string.IsNullOrEmpty(StringValue))
                {
                    return StringValue;
                }

                return "-";
            }
        }

        /// <summary>判定结果文本（未测试/未判定 "N/A"；OK/NG；恒显常量，与语言设置无关）</summary>
        public string ResultText => !IsTested
            ? "N/A"
            : IsOk
                ? IsJudged
                    ? "OK"
                    : "N/A"
                : "NG";

        /// <summary>
        /// 语言切换时刷新 <see cref="ResultText"/> 与 <see cref="ValueText"/>
        /// （值输出名兜底本地化；由宿主页派发，避免短生命周期对象直接订阅单例事件造成泄漏）
        /// </summary>
        public void RaiseResultTextChanged()
        {
            this.RaisePropertyChanged(nameof(ResultText));
            this.RaisePropertyChanged(nameof(ResultForegroundBrush));
            this.RaisePropertyChanged(nameof(XText));
            this.RaisePropertyChanged(nameof(YText));
            this.RaisePropertyChanged(nameof(ValueText));
            this.RaisePropertyChanged(nameof(ShowXRow));
            this.RaisePropertyChanged(nameof(ShowYRow));
        }

        // 画刷由宿主 VM 同名工具方法提供
        private static MediaBrush? ParseColorBrushStatic(string? colorText)
            => StationViewModel.ParseColorBrush(colorText);

        private static MediaBrush ThemeBrushStatic(string resourceKey)
            => StationViewModel.ThemeBrush(resourceKey);
    }
}
