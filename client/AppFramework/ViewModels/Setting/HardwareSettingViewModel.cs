using System.Collections.ObjectModel;
using System.Windows;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Plugins;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Hardware.Scan.Plugins;
using AppFramework.Module;
using AppFramework.Orchestration.Hardware;
using AppFramework.Orchestration.Stations;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 硬件设置 ViewModel：工位设置（数量 + 每工位采集器/PLC/扫码枪引用与 X/Y 通道选择 + 图表外观）、
    /// 数据采集器实例 CRUD（连接参数由插件描述符声明，动态表单）、PLC 连接实例 CRUD、
    /// 扫码枪实例 CRUD（自启动 + 取码方式）、仪器实例 CRUD（自启动 + 自动重连）。保存时校验名称唯一/参数合法/引用存在，
    /// 写盘后经硬件引导服务热重载（增删改与自启动即时生效；工位结构变化提示重启）。
    /// 档案选择由工位页负责持久化（记录上次选择），本页不提供默认档案设置。
    /// </summary>
    public class HardwareSettingViewModel : ViewModelBase
    {
        private readonly IConfigManager? _configManager;
        private readonly INotificationService _notification;
        private readonly IStationOrchestrator? _stationOrchestrator;
        private readonly IHardwareBootstrapService? _hardwareBootstrap;
        private readonly IReadOnlyList<ICollectorPluginDescriptor> _collectorPlugins;
        private readonly IReadOnlyList<IPlcPluginDescriptor> _plcPlugins;
        private readonly IReadOnlyList<IScanPluginDescriptor> _scanPlugins;
        private readonly IReadOnlyList<IInstrumentPluginDescriptor> _instrumentPlugins;
        private readonly IReadOnlyList<IServoPressPluginDescriptor> _servoPressPlugins;
        private readonly IReadOnlyList<IAndroidDevicePluginDescriptor> _androidDevicePlugins;
        private readonly ITestModuleRegistry? _moduleRegistry;
        private readonly IServiceProvider? _services;

        private HardwareSettings _hardwareSettings = new();

        // 通道显示单位覆盖快照（按采集器实例名索引）：加载时读入用于回填采集器页输入框，保存时全量回写。
        private ChannelDisplayUnitSettings _displayUnits = new();

        // 六类硬件分区子 VM（持有各自集合与配置读写）；本 VM 仅协调与保存。
        private readonly CollectorSectionViewModel _collectorSection;
        private readonly PlcSectionViewModel _plcSection;
        private readonly ServoPressSectionViewModel _servoPressSection;
        private readonly ScanSectionViewModel _scanSection;
        private readonly InstrumentSectionViewModel _instrumentSection;
        private readonly AndroidDeviceSectionViewModel _androidDeviceSection;
        private readonly StationSectionViewModel _stationSection;

        /// <summary>加载/初始化期间抑制编辑联动（名称同步、通道重建等）</summary>
        private bool _suppressLinkage;

        /// <summary>通道勾选重建期间抑制选择联动（防重建回调环）</summary>
        private bool _suppressChannelLinkage;

        private sealed class EmptyServiceProvider : IServiceProvider
        {
            public static readonly EmptyServiceProvider Instance = new();
            public object? GetService(Type serviceType) => null;
        }

        #region 工位设置

        private int _stationCount = 1;

        /// <summary>工位数量（1-64，变更时同步增删工位配置行）</summary>
        public int StationCount
        {
            get => _stationCount;
            set
            {
                int clamped = Math.Clamp(value, 1, 64);
                if (clamped == _stationCount)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _stationCount, clamped);
                _stationSection.SyncStationCollection(clamped);
            }
        }

        /// <summary>每工位配置行集合（委托工位分区子 VM）</summary>
        public ObservableCollection<StationSettingItemViewModel> Stations => _stationSection.Items;

        /// <summary>工位「模块」下拉选项（委托工位分区子 VM）</summary>
        public IReadOnlyList<PluginTypeOption> ModuleOptions => _stationSection.ModuleOptions;

        /// <summary>无模块注册表时的默认模块（清单首项；null = 不做能力过滤）</summary>
        internal ITestModuleDescriptor? DefaultModule => _moduleRegistry?.Modules.FirstOrDefault();

        /// <summary>按工位绑定模块解析描述符（空/未知回退首模块；无注册表返回 null）</summary>
        internal ITestModuleDescriptor? ResolveStationModule(string? moduleId)
            => _moduleRegistry is null ? null : _moduleRegistry.ResolveOrDefault(moduleId);

        #endregion

        #region 数据采集器设置

        /// <summary>采集器实例配置行集合（委托采集器分区子 VM）</summary>
        public ObservableCollection<CollectorSettingItemViewModel> Collectors => _collectorSection.Items;

        /// <summary>采集器名称列表（供工位下拉选择；委托采集器分区子 VM）</summary>
        public ObservableCollection<string> CollectorNames => _collectorSection.Names;

        /// <summary>采集器插件类型下拉选项（委托采集器分区子 VM）</summary>
        public IReadOnlyList<PluginTypeOption> CollectorTypeOptions => _collectorSection.TypeOptions;

        /// <summary>本分支是否装配了采集器插件（安装器裁剪后为 false → 设置页隐藏「数据采集器」页）</summary>
        public bool ShowsCollectorSettings => _collectorPlugins.Count > 0;

        #endregion

        #region PLC 连接设置

        /// <summary>PLC 连接实例配置行集合（委托 PLC 分区子 VM）</summary>
        public ObservableCollection<PlcSettingItemViewModel> Plcs => _plcSection.Items;

        /// <summary>PLC 名称列表（供工位下拉选择；委托 PLC 分区子 VM）</summary>
        public ObservableCollection<string> PlcNames => _plcSection.Names;

        /// <summary>PLC 插件类型下拉选项（委托 PLC 分区子 VM）</summary>
        public IReadOnlyList<PluginTypeOption> PlcTypeOptions => _plcSection.TypeOptions;

        /// <summary>本分支是否装配了 PLC 插件（安装器裁剪后为 false → 设置页隐藏「PLC 连接」页）</summary>
        public bool ShowsPlcSettings => _plcPlugins.Count > 0;

        #endregion

        #region 伺服压机设置（需求4：独立硬件，不复用 PLC 设置页）

        /// <summary>伺服压机实例配置行集合（委托压机分区子 VM）</summary>
        public ObservableCollection<ServoPressSettingItemViewModel> ServoPresses => _servoPressSection.Items;

        /// <summary>伺服压机名称列表（供工位下拉选择；委托压机分区子 VM）</summary>
        public ObservableCollection<string> ServoPressNames => _servoPressSection.Names;

        /// <summary>伺服压机插件类型下拉选项（委托压机分区子 VM）</summary>
        public IReadOnlyList<PluginTypeOption> ServoPressTypeOptions => _servoPressSection.TypeOptions;

        /// <summary>本分支是否装配了伺服压机插件（安装器裁剪后为 false → 设置页隐藏「伺服压机」页）</summary>
        public bool ShowsServoPressSettings => _servoPressPlugins.Count > 0;

        #endregion

        #region 扫码枪设置

        /// <summary>扫码枪实例配置行集合（委托扫码枪分区子 VM）</summary>
        public ObservableCollection<ScanSettingItemViewModel> Scanners => _scanSection.Items;

        /// <summary>扫码枪名称列表（供工位下拉选择；委托扫码枪分区子 VM）</summary>
        public ObservableCollection<string> ScannerNames => _scanSection.Names;

        /// <summary>扫码枪插件类型下拉选项（委托扫码枪分区子 VM）</summary>
        public IReadOnlyList<PluginTypeOption> ScanTypeOptions => _scanSection.TypeOptions;

        /// <summary>取码方式下拉选项（委托扫码枪分区子 VM）</summary>
        public IReadOnlyList<CodeRoutingModeOption> CodeRoutingModeOptions => _scanSection.CodeRoutingModeOptions;

        /// <summary>本分支是否装配了扫码枪插件（安装器裁剪后为 false → 设置页隐藏「扫码枪」页）</summary>
        public bool ShowsScanSettings => _scanPlugins.Count > 0;

        #endregion

        #region 仪器设置

        /// <summary>仪器实例配置行集合（委托仪器分区子 VM）</summary>
        public ObservableCollection<InstrumentSettingItemViewModel> Instruments => _instrumentSection.Items;

        /// <summary>仪器插件类型下拉选项（委托仪器分区子 VM）</summary>
        public IReadOnlyList<PluginTypeOption> InstrumentTypeOptions => _instrumentSection.TypeOptions;

        /// <summary>本分支是否装配了仪器插件（安装器裁剪后为 false → 设置页隐藏「仪器」页）</summary>
        public bool ShowsInstrumentSettings => _instrumentPlugins.Count > 0;

        #endregion

        #region 安卓设备设置

        public ObservableCollection<AndroidDeviceSettingItemViewModel> AndroidDevices => _androidDeviceSection.Items;
        public IReadOnlyList<PluginTypeOption> AndroidDeviceTypeOptions => _androidDeviceSection.TypeOptions;
        public bool ShowsAndroidDeviceSettings => _androidDevicePlugins.Count > 0;

        #endregion

        #region 命令与按钮状态

        public ReactiveCommand<RxVoid, RxVoid> SaveCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ResetCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ResetToDefaultCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AddCollectorCommand { get; }
        public ReactiveCommand<CollectorSettingItemViewModel, RxVoid> RemoveCollectorCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AddPlcCommand { get; }
        public ReactiveCommand<PlcSettingItemViewModel, RxVoid> RemovePlcCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AddServoPressCommand { get; }
        public ReactiveCommand<ServoPressSettingItemViewModel, RxVoid> RemoveServoPressCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AddScannerCommand { get; }
        public ReactiveCommand<ScanSettingItemViewModel, RxVoid> RemoveScannerCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AddInstrumentCommand { get; }
        public ReactiveCommand<InstrumentSettingItemViewModel, RxVoid> RemoveInstrumentCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AddAndroidDeviceCommand { get; }
        public ReactiveCommand<AndroidDeviceSettingItemViewModel, RxVoid> RemoveAndroidDeviceCommand { get; }

        // 保存/重置按钮权限（响应式，随登录状态自动更新）
        private readonly ObservableAsPropertyHelper<bool> _canSave;
        public bool CanSave => _canSave.Value;

        private readonly ObservableAsPropertyHelper<bool> _canReset;
        public bool CanReset => _canReset.Value;

        // 添加/删除设备按钮权限（复用 AddNewButton/DeleteButton）
        private readonly ObservableAsPropertyHelper<bool> _canAdd;
        /// <summary>添加设备按钮可用性</summary>
        public bool CanAdd => _canAdd.Value;

        private readonly ObservableAsPropertyHelper<bool> _canDelete;
        /// <summary>删除设备按钮可用性</summary>
        public bool CanDelete => _canDelete.Value;

        // 按钮状态
        private SaveButtonState _buttonState = SaveButtonState.Default;
        public SaveButtonState ButtonState
        {
            get => _buttonState;
            set => this.RaiseAndSetIfChanged(ref _buttonState, value);
        }

        #endregion

        public HardwareSettingViewModel(
            IConfigManager configManager,
            INotificationService notification,
            IPermissionService permissionService,
            IStationOrchestrator stationOrchestrator,
            IHardwareBootstrapService hardwareBootstrap,
            IEnumerable<ICollectorPluginDescriptor> collectorPlugins,
            IEnumerable<IPlcPluginDescriptor> plcPlugins,
            IEnumerable<IScanPluginDescriptor> scanPlugins,
            IEnumerable<IInstrumentPluginDescriptor> instrumentPlugins,
            IEnumerable<IServoPressPluginDescriptor> servoPressPlugins,
            IEnumerable<IAndroidDevicePluginDescriptor> androidDevicePlugins,
            ITestModuleRegistry? moduleRegistry = null,
            IServiceProvider? services = null)
        {
            _configManager = configManager;
            _notification = notification;
            _stationOrchestrator = stationOrchestrator;
            _hardwareBootstrap = hardwareBootstrap;
            _collectorPlugins = collectorPlugins.ToList();
            _plcPlugins = plcPlugins.ToList();
            _scanPlugins = scanPlugins.ToList();
            _instrumentPlugins = instrumentPlugins.ToList();
            _servoPressPlugins = servoPressPlugins.ToList();
            _androidDevicePlugins = androidDevicePlugins.ToList();
            _moduleRegistry = moduleRegistry;
            _services = services;
            _collectorSection = new CollectorSectionViewModel(this, _collectorPlugins);
            _plcSection = new PlcSectionViewModel(this, _plcPlugins);
            _servoPressSection = new ServoPressSectionViewModel(this, _servoPressPlugins);
            _scanSection = new ScanSectionViewModel(this, _scanPlugins);
            _instrumentSection = new InstrumentSectionViewModel(this, _instrumentPlugins);
            _androidDeviceSection = new AndroidDeviceSectionViewModel(this, _androidDevicePlugins);
            _stationSection = new StationSectionViewModel(this, moduleRegistry?.Modules ?? []);
            LoadSettings();

            // 创建命令
            SaveCommand = ReactiveCommand.CreateFromTask(SaveSettingsAsync);
            ResetCommand = ReactiveCommand.Create(LoadSettings);
            ResetToDefaultCommand = ReactiveCommand.Create(ResetToDefaultSettings);
            AddCollectorCommand = ReactiveCommand.Create(_collectorSection.Add);
            RemoveCollectorCommand = ReactiveCommand.Create<CollectorSettingItemViewModel>(_collectorSection.Remove);
            AddPlcCommand = ReactiveCommand.Create(_plcSection.Add);
            RemovePlcCommand = ReactiveCommand.Create<PlcSettingItemViewModel>(_plcSection.Remove);
            AddServoPressCommand = ReactiveCommand.Create(_servoPressSection.Add);
            RemoveServoPressCommand = ReactiveCommand.Create<ServoPressSettingItemViewModel>(_servoPressSection.Remove);
            AddScannerCommand = ReactiveCommand.Create(_scanSection.Add);
            RemoveScannerCommand = ReactiveCommand.Create<ScanSettingItemViewModel>(_scanSection.Remove);
            AddInstrumentCommand = ReactiveCommand.Create(_instrumentSection.Add);
            RemoveInstrumentCommand = ReactiveCommand.Create<InstrumentSettingItemViewModel>(_instrumentSection.Remove);
            AddAndroidDeviceCommand = ReactiveCommand.Create(_androidDeviceSection.Add);
            RemoveAndroidDeviceCommand = ReactiveCommand.Create<AndroidDeviceSettingItemViewModel>(_androidDeviceSection.Remove);

            // 按钮权限（响应式，随登录状态自动更新）
            _canSave = permissionService.ObservePermission(PermissionType.SaveButton)
                .ToProperty(this, x => x.CanSave);
            _canReset = permissionService.ObservePermission(PermissionType.ResetButton)
                .ToProperty(this, x => x.CanReset);
            _canAdd = permissionService.ObservePermission(PermissionType.AddNewButton)
                .ToProperty(this, x => x.CanAdd);
            _canDelete = permissionService.ObservePermission(PermissionType.DeleteButton)
                .ToProperty(this, x => x.CanDelete);
        }

        /// <summary>
        /// 从六个硬件配置文件（CollectorSettings / PlcSettings / ServoPressSettings / ScanSettings /
        /// InstrumentSettings / StationSettings）装配到界面属性：
        /// 采集器/PLC 集合空时补默认行（压机允许为空）；工位引用（采集器/通道/PLC/压机/扫码枪）
        /// 按回退规则规范化并记录日志。
        /// </summary>
        public void LoadSettings()
        {
            try
            {
                _suppressLinkage = true;
                _hardwareSettings = _configManager?.ReadHardware() ?? new HardwareSettings();

                // 通道显示单位（独立文件）：读入快照供采集器页回填每通道单位输入框
                _displayUnits = _configManager?.Get<ChannelDisplayUnitSettings>() ?? new ChannelDisplayUnitSettings();

                // 工位数量：直接赋值字段避免触发集合联动，随后整体重建集合
                _stationCount = Math.Clamp(_hardwareSettings.StationCount, 1, 64);
                this.RaisePropertyChanged(nameof(StationCount));

                // 采集器/PLC/压机/扫码枪/仪器/工位六段由各自分区子 VM 加载（空采集器/PLC 列表补默认行）
                _collectorSection.Load(_hardwareSettings.Collectors);
                _plcSection.Load(_hardwareSettings.Plcs);
                _servoPressSection.Load(_hardwareSettings.ServoPresses);
                _scanSection.Load(_hardwareSettings.Scanners);
                _instrumentSection.Load(_hardwareSettings.Instruments);
                _androidDeviceSection.Load(_hardwareSettings.AndroidDevices);

                // 名称下拉（工位行的引用回退依赖以上集合，须先重建）
                _collectorSection.RebuildNames();
                _plcSection.RebuildNames();
                _servoPressSection.RebuildNames();
                _scanSection.RebuildNames();

                // 工位配置行（采集器/通道/PLC/压机/扫码枪引用按回退规则规范化）
                _stationSection.Load(_stationCount, _hardwareSettings.Stations);

            }
            catch (Exception ex)
            {
                AppLogger.Error(LanguageManager.Instance["CSV_LoadFailed"] + ": " + ex.Message, ex, category: LogCategory.Config);
            }
            finally
            {
                _suppressLinkage = false;
            }
        }

        /// <summary>
        /// 恢复默认设置（四段各自写盘后通道绑定同样即时生效）。
        /// 不再返回 Task：写盘改走同步 Reset（本方法此前唯一的 await 已取消），
        /// 保持 ReactiveCommand.Create 绑定的普通同步命令，少一处 async void。
        /// </summary>
        private void ResetToDefaultSettings()
        {
            try
            {
                // 显示二次确认弹窗
                var result = AppFramework.UI.Controls.AntMessageBox.Show(
                    LanguageManager.Instance["CSV_ConfirmResetDefault"],
                    LanguageManager.Instance["CSV_ConfirmResetDefaultTitle"],
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Question);

                if (result == MessageBoxResult.Yes || result == MessageBoxResult.OK)
                {
                    // 六段一起恢复默认：拆文件后“恢复默认”必须覆盖全部硬件段，
                    // 漏一段会留下半新半旧的配置（工位引用可能指向已被重置的设备名）。
                    _hardwareSettings = _configManager?.ResetHardware() ?? new HardwareSettings();
                    LoadSettings();

                    // 恢复默认后通道绑定即时生效（其余变更重启后生效）
                    _stationOrchestrator?.ApplyChannelBindings();

                    // 记录日志
                    AppLogger.Info(LanguageManager.Instance["CSV_ResetDefaultSuccessLog"], category: LogCategory.Config);

                    // 显示成功提示
                    _notification.Success(LanguageManager.Instance["CSV_ResetDefaultSuccess"]);
                }
            }
            catch (Exception ex)
            {
                // 记录错误日志
                AppLogger.Error(LanguageManager.Instance["CSV_ResetDefaultFailed"] + ": " + ex.Message, ex, category: LogCategory.Config);
                // 显示错误提示
                _notification.Error(LanguageManager.Instance["CSV_ResetDefaultFailed"]);
            }
        }

        /// <summary>
        /// 保存设置：前置校验 → 五段各自 Update 写盘 → 硬件热重载（增删改与自启动即时生效；工位结构变化提示重启）
        /// → 应用工位通道绑定。
        /// </summary>
        private async Task SaveSettingsAsync()
        {
            // 设置保存状态
            ButtonState = SaveButtonState.Saving;

            // 前置校验：失败提示并中止
            if (!ValidateSettings(out string validationMessage))
            {
                _notification.Warning(validationMessage);
                ButtonState = SaveButtonState.Failed;
                return;
            }

            try
            {
                // F3 分段细粒度更新 + §3.3-3 拆文件：六段各自 Update 到自己的 json，
                // 每段在同一文件信号量内读-改-写（段内原子），不再全量覆写单一文件；
                // 各段的 Version 等未触及字段自然保留。段间顺序：先设备四段、后工位段
                // （工位以设备名为引用，需设备先落盘，与既有回退语义一致）。
                if (_configManager != null)
                {
                    await _configManager.UpdateAsync<CollectorSettings>(s => s.Collectors = _collectorSection.ToConfigs());
                    await _configManager.UpdateAsync<PlcSettings>(s => s.Plcs = _plcSection.ToConfigs());
                    await _configManager.UpdateAsync<ServoPressSettings>(s => s.ServoPresses = _servoPressSection.ToConfigs());
                    await _configManager.UpdateAsync<ScanSettings>(s => s.Scanners = _scanSection.ToConfigs());
                    await _configManager.UpdateAsync<InstrumentSettings>(s => s.Instruments = _instrumentSection.ToConfigs());
                    await _configManager.UpdateAsync<AndroidDeviceSettings>(s => s.AndroidDevices = _androidDeviceSection.ToConfigs());

                    // 通道显示单位（独立文件）：先清空再按当前采集器全量回写（改名/删实例不留残键；空单位不落盘=回退默认）
                    await _configManager.UpdateAsync<ChannelDisplayUnitSettings>(u =>
                    {
                        u.ClearAll();
                        foreach (CollectorSettingItemViewModel collector in Collectors)
                        {
                            foreach (KeyValuePair<string, string> pair in collector.CollectUnits())
                            {
                                u.SetValue(collector.Name, pair.Key, pair.Value);
                            }
                        }
                    });
                    await _configManager.UpdateAsync<StationSettings>(s =>
                    {
                        // 工位段按索引保留 ProfileName 与识别码（识别码以盘上最新值为准，
                        // 避免本页旧副本覆盖工位页刚刷新的码）。
                        s.StationCount = StationCount;
                        _stationSection.WriteTo(s, s.Stations ?? []);
                    });

                    // 以盘上新值重新装配聚合快照：后续热重载与界面都以此为准
                    _hardwareSettings = _configManager.ReadHardware();
                }
                else
                {
                    // 无配置管理器（降级/测试路径）：仅在内存装配快照，不落盘
                    _hardwareSettings = new HardwareSettings
                    {
                        StationCount = StationCount,
                        Collectors = _collectorSection.ToConfigs(),
                        Plcs = _plcSection.ToConfigs(),
                        ServoPresses = _servoPressSection.ToConfigs(),
                        Scanners = _scanSection.ToConfigs(),
                        Instruments = _instrumentSection.ToConfigs(),
                        AndroidDevices = _androidDeviceSection.ToConfigs(),
                        Stations = _stationSection.ToConfigs(_hardwareSettings.Stations ?? []),
                    };
                }

                // 硬件热重载：新增/删除/修改与自启动变更即时生效（工位结构变化提示重启）
                HardwareReloadResult? reload = null;
                if (_hardwareBootstrap is not null)
                {
                    reload = await _hardwareBootstrap.ReloadAsync(_hardwareSettings);
                }

                // 工位通道绑定即时生效（同采集器类型内；跨类型/未知采集器跳过并记录日志）
                _stationOrchestrator?.ApplyChannelBindings();

                // 保存成功
                ButtonState = SaveButtonState.Success;
                if (reload is null)
                {
                    _notification.Success(LanguageManager.Instance["HSW_SaveChannelApplied"]);
                }
                else if (reload.Failed.Count > 0)
                {
                    _notification.Warning(string.Format(
                        LanguageManager.Instance["HSW_ReloadPartialFailed"], string.Join("、", reload.Failed)));
                }
                else if (reload.NeedRestart)
                {
                    _notification.Warning(LanguageManager.Instance["HSW_ReloadNeedRestart"]);
                }
                else
                {
                    _notification.Success(string.Format(LanguageManager.Instance["HSW_ReloadApplied"], reload.Applied));
                }
            }
            catch (Exception ex)
            {
                // 日志记录
                AppLogger.Error(LanguageManager.Instance["CSV_SaveFailed"] + ": " + ex.Message, ex, category: LogCategory.Config);
                // 保存失败
                ButtonState = SaveButtonState.Failed;
            }
        }

        /// <summary>
        /// 保存前校验（失败返回 false 并给出本地化提示）：
        /// 采集器/PLC 清单非空（仅当存在使用该硬件的工位时才要求）、名称非空且唯一、
        /// 整型参数可解析且在范围内、扫码枪/仪器/伺服压机（均可为空）名称非空且唯一、
        /// 伺服压机设备参数由模块面板自校、工位名称唯一、模块所用的硬件引用存在、
        /// 数据通道满足模块声明的必需角色。
        /// 工位级判据统一取 StationSettingItemViewModel 的 ShowsXxx（与行显隐同一事实源）：
        /// 模块能力空集时对应选择项已隐藏、绑定已被清空，不得再要求绑定。
        /// </summary>
        private bool ValidateSettings(out string message)
        {
            message = string.Empty;

            // 全部工位都不使用采集器/PLC 时不要求清单非空（无工位时保守沿用旧规则）
            if (Collectors.Count == 0 && (Stations.Count == 0 || Stations.Any(s => s.ShowsCollector)))
            {
                message = LanguageManager.Instance["HSW_ValidationCollectorRequired"];
                return false;
            }

            if (Plcs.Count == 0 && (Stations.Count == 0 || Stations.Any(s => s.ShowsPlc)))
            {
                message = LanguageManager.Instance["HSW_ValidationPlcRequired"];
                return false;
            }

            // 采集器：名称非空且唯一 + 连接参数合法
            if (!ValidateDeviceItems(
                    Collectors.Select(c => (c.Name, (IReadOnlyList<ConnectionPropertyEditorViewModel>)c.SettingsEditors)),
                    out message))
            {
                return false;
            }

            // PLC：名称非空且唯一 + 连接参数合法
            if (!ValidateDeviceItems(
                    Plcs.Select(p => (p.Name, (IReadOnlyList<ConnectionPropertyEditorViewModel>)p.SettingsEditors)),
                    out message))
            {
                return false;
            }

            // 扫码枪：名称非空且唯一 + 连接参数合法（可为空列表）
            if (!ValidateDeviceItems(
                    Scanners.Select(s => (s.Name, (IReadOnlyList<ConnectionPropertyEditorViewModel>)s.SettingsEditors)),
                    out message))
            {
                return false;
            }

            // 伺服压机：名称非空且唯一 + 连接参数合法（可为空列表：未装压机/仅用旧 PLC 路径时未配）
            if (!ValidateDeviceItems(
                    ServoPresses.Select(p => (p.Name, (IReadOnlyList<ConnectionPropertyEditorViewModel>)p.SettingsEditors)),
                    out message))
            {
                return false;
            }

            // 伺服压机设备参数：由模块面板自校（越界/单调性等），文案由面板给出后聚合
            List<string> servoPressParameterErrors = _servoPressSection.ValidateParameters();
            if (servoPressParameterErrors.Count > 0)
            {
                message = string.Join("；", servoPressParameterErrors);
                return false;
            }

            // 仪器：名称非空且唯一 + 连接参数合法（可为空列表）
            if (!ValidateDeviceItems(
                    Instruments.Select(i => (i.Name, (IReadOnlyList<ConnectionPropertyEditorViewModel>)i.SettingsEditors)),
                    out message))
            {
                return false;
            }

            if (!ValidateDeviceItems(
                    AndroidDevices.Select(a => (a.Name, (IReadOnlyList<ConnectionPropertyEditorViewModel>)a.SettingsEditors)),
                    out message))
            {
                return false;
            }

            if (AndroidDevices.Any(a => string.IsNullOrWhiteSpace(a.SettingsEditors.FirstOrDefault(e => e.Key == "SerialNumber")?.Value)))
            {
                message = LanguageManager.Instance["HSW_ValidationAndroidSerialRequired"];
                return false;
            }

            // 扫码枪类型约束：USB 扫码枪底层为全局键盘钩子，全工程仅允许创建一个实例
            if (Scanners.Count(s => string.Equals(s.TypeId, HardwareDeviceTypes.ScanUsb, StringComparison.Ordinal)) > 1)
            {
                message = LanguageManager.Instance["HSW_ValidationUsbScannerLimit"];
                return false;
            }

            // 工位：名称非空且唯一 + 本模块所用硬件的引用存在
            HashSet<string> stationNames = new(StringComparer.OrdinalIgnoreCase);
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.IsNullOrWhiteSpace(station.StationName))
                {
                    message = LanguageManager.Instance["HSW_ValidationNameRequired"];
                    return false;
                }

                if (!stationNames.Add(station.StationName))
                {
                    message = string.Format(LanguageManager.Instance["HSW_ValidationDuplicateName"], station.StationName);
                    return false;
                }

                // 采集器：仅在本工位模块使用采集器时校验（如绝缘耐压空集能力→项已隐藏且绑定已清）
                if (station.ShowsCollector
                    && (string.IsNullOrWhiteSpace(station.CollectorName)
                        || !Collectors.Any(c => string.Equals(c.Name, station.CollectorName, StringComparison.OrdinalIgnoreCase))))
                {
                    message = string.Format(
                        LanguageManager.Instance["HSW_ValidationBindingMissing"], station.StationName, station.CollectorName);
                    return false;
                }

                if (station.ShowsPlc
                    && (string.IsNullOrWhiteSpace(station.PlcName)
                        || !Plcs.Any(p => string.Equals(p.Name, station.PlcName, StringComparison.OrdinalIgnoreCase))))
                {
                    message = string.Format(
                        LanguageManager.Instance["HSW_ValidationPlcMissing"], station.StationName, station.PlcName);
                    return false;
                }

                if (station.ShowsInstrument)
                {
                    ModuleCapabilities? instrumentCaps = ResolveStationModule(station.ModuleId)?.Capabilities;
                    InstrumentSettingItemViewModel? boundInstrument = Instruments.FirstOrDefault(i =>
                        string.Equals(i.Name, station.InstrumentName, StringComparison.OrdinalIgnoreCase));
                    if (boundInstrument is null
                        || (instrumentCaps is not null && !instrumentCaps.IsInstrumentTypeAllowed(boundInstrument.TypeId)))
                    {
                        message = string.Format(
                            LanguageManager.Instance["HSW_ValidationInstrumentBindingInvalid"],
                            station.StationName, station.InstrumentName);
                        return false;
                    }
                }

                // 伺服压机：允许未绑定（旧配置只填了 PLC 时运行时按回退规则走 PLC），
                // 但一旦填了就必须是存在的实例（避免指向已删实例的悬空引用）。
                if (station.ShowsServoPress
                    && !string.IsNullOrWhiteSpace(station.ServoPressName)
                    && !ServoPresses.Any(p => string.Equals(p.Name, station.ServoPressName, StringComparison.OrdinalIgnoreCase)))
                {
                    message = string.Format(
                        LanguageManager.Instance["HSW_ValidationBindingMissing"], station.StationName, station.ServoPressName);
                    return false;
                }

                if (station.ShowsAndroidDevice)
                {
                    ModuleCapabilities? androidCaps = ResolveStationModule(station.ModuleId)?.Capabilities;
                    AndroidDeviceSettingItemViewModel? boundAndroid = AndroidDevices.FirstOrDefault(a =>
                        string.Equals(a.Name, station.AndroidDeviceName, StringComparison.OrdinalIgnoreCase));
                    if (boundAndroid is null
                        || (androidCaps is not null && !androidCaps.IsAndroidDeviceTypeAllowed(boundAndroid.TypeId)))
                    {
                        message = string.Format(
                            LanguageManager.Instance["HSW_ValidationAndroidBindingInvalid"],
                            station.StationName, station.AndroidDeviceName);
                        return false;
                    }
                }

                // 数据通道：按工位模块 Capabilities.Channels 声明的必需角色数量校验（缺必需角色 → 阻止保存）
                if (!ValidateStationChannels(station, out string channelMessage))
                {
                    message = channelMessage;
                    return false;
                }
            }

            // 需求4：模块工位设置面板校验（面板返回本地化错误，聚合后阻断保存）
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (station.SettingsPanel is IStationSettingsPanel panel)
                {
                    IReadOnlyList<string> errors = panel.Validate();
                    if (errors.Count > 0)
                    {
                        message = string.Join("；", errors);
                        return false;
                    }
                }
            }

            message = string.Empty;
            return true;
        }

        /// <summary>
        /// 校验工位选定通道是否满足其模块声明的必需通道角色（Capabilities.Channels 中 Required 项）。
        /// 有序选定通道第 k 个对应第 k 个必需角色；不足则阻止保存并提示缺失角色名。
        /// 模块明确声明不使用采集通道（Channels 空集，通道行已隐藏）时不校验；
        /// 无模块注册表或模块声明的角色均非必需时回退旧的「至少 2 个」规则（保持既有行为）。
        /// </summary>
        private bool ValidateStationChannels(StationSettingItemViewModel station, out string message)
        {
            if (!station.ShowsChannels)
            {
                // 本工位模块无采集通道需求（如绝缘耐压走仪表自动化）：无从勾选，不参与通道校验
                message = string.Empty;
                return true;
            }

            IReadOnlyList<ChannelRoleDescriptor>? roles = ResolveStationModule(station.ModuleId)?.Capabilities.Channels;
            List<ChannelRoleDescriptor> required = roles?.Where(r => r.Required).ToList() ?? [];

            if (required.Count == 0)
            {
                // 无模块注册表（或模块声明的通道角色均非必需）：回退旧的至少 2 通道规则
                if (station.SelectedChannels.Count < 2)
                {
                    message = string.Format(
                        LanguageManager.Instance["HSW_ValidationChannelRequired"], station.StationName);
                    return false;
                }

                message = string.Empty;
                return true;
            }

            if (station.SelectedChannels.Count >= required.Count)
            {
                message = string.Empty;
                return true;
            }

            string missing = string.Join("、", required
                .Skip(station.SelectedChannels.Count)
                .Select(r => LanguageManager.Instance[r.DisplayNameResKey]));
            message = string.Format(
                LanguageManager.Instance["HSW_ValidationChannelRoleRequired"], station.StationName, missing);
            return false;
        }

        /// <summary>校验设备实例行：名称非空且唯一 + 连接参数逐项合法</summary>
        private static bool ValidateDeviceItems(
            IEnumerable<(string Name, IReadOnlyList<ConnectionPropertyEditorViewModel> Editors)> devices,
            out string message)
        {
            message = string.Empty;
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach ((string name, IReadOnlyList<ConnectionPropertyEditorViewModel> editors) in devices)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    message = LanguageManager.Instance["HSW_ValidationNameRequired"];
                    return false;
                }

                if (!names.Add(name))
                {
                    message = string.Format(LanguageManager.Instance["HSW_ValidationDuplicateName"], name);
                    return false;
                }

                foreach (ConnectionPropertyEditorViewModel editor in editors)
                {
                    if (!editor.Validate())
                    {
                        message = string.Format(
                            LanguageManager.Instance["HSW_ValidationValueInvalid"], name, editor.DisplayName);
                        return false;
                    }
                }
            }

            return true;
        }

        #region 采集器/PLC 实例构建与解析

        /// <summary>由配置构建采集器配置行（编辑器取描述符默认值并回填字典，缺失键回退默认）</summary>
        internal CollectorSettingItemViewModel CreateCollectorItem(CollectorConfig config)
        {
            ICollectorPluginDescriptor? descriptor = ResolveCollectorDescriptor(config.TypeId);
            if (descriptor is null)
            {
                AppLogger.Warn($"采集器 {config.Name} 的类型 {config.TypeId} 无插件描述符，连接参数编辑不可用", "Setting", category: LogCategory.Config);
            }

            CollectorSettingItemViewModel item = new(this, descriptor?.TypeId ?? config.TypeId, config.Name)
            {
                AutoStart = config.AutoStart,
                AutoReconnect = config.AutoReconnect,
                ReconnectIntervalSeconds = config.ReconnectIntervalSeconds,
            };
            if (descriptor is not null)
            {
                item.RebuildEditors(descriptor.ConnectionProperties);
                item.LoadValues(config.Settings);
                // 本采集器实例的通道单位覆盖（按采集器名索引）：逐通道从 _displayUnits 取回填入编辑行
                Dictionary<string, string> units = new(StringComparer.OrdinalIgnoreCase);
                foreach (ChannelDescriptor channel in descriptor.Channels)
                {
                    string? configuredUnit = _displayUnits.GetValue(config.Name, channel.Id);
                    if (!string.IsNullOrWhiteSpace(configuredUnit))
                    {
                        units[channel.Id] = configuredUnit;
                    }
                }

                item.LoadChannelNames(descriptor.Channels, config.ChannelDisplayNames, units);
                item.RefreshChannelsSummary(descriptor.Channels);
            }

            return item;
        }

        /// <summary>由配置构建 PLC 配置行（编辑器取描述符默认值并回填字典）</summary>
        internal PlcSettingItemViewModel CreatePlcItem(PlcConnectionConfig config)
        {
            IPlcPluginDescriptor? descriptor = ResolvePlcDescriptor(config.TypeId);
            if (descriptor is null)
            {
                AppLogger.Warn($"PLC {config.Name} 的类型 {config.TypeId} 无插件描述符，连接参数编辑不可用", "Setting", category: LogCategory.Config);
            }

            PlcSettingItemViewModel item = new(this, descriptor?.TypeId ?? config.TypeId, config.Name)
            {
                AutoStart = config.AutoStart,
                AutoReconnect = config.AutoReconnect,
                ReconnectIntervalSeconds = config.ReconnectIntervalSeconds,
            };
            if (descriptor is not null)
            {
                item.RebuildEditors(descriptor.ConnectionProperties);
                item.LoadValues(config.Settings);
            }

            return item;
        }

        /// <summary>由配置构建伺服压机实例行（连接参数取描述符默认值 + 模块参数面板按类型创建）</summary>
        internal ServoPressSettingItemViewModel CreateServoPressItem(ServoPressInstanceConfig config)
        {
            IServoPressPluginDescriptor? descriptor = ResolveServoPressDescriptor(config.TypeId);
            if (descriptor is null)
            {
                AppLogger.Warn($"伺服压机 {config.Name} 的类型 {config.TypeId} 无插件描述符，连接参数编辑不可用", "Setting", category: LogCategory.Config);
            }

            ServoPressSettingItemViewModel item = new(this, descriptor?.TypeId ?? config.TypeId, config.Name)
            {
                AutoStart = config.AutoStart,
                AutoReconnect = config.AutoReconnect,
                ReconnectIntervalSeconds = config.ReconnectIntervalSeconds,
            };
            if (descriptor is not null)
            {
                item.RebuildEditors(descriptor.ConnectionProperties);
                item.LoadValues(config.Settings);
            }

            // 设备参数（模块专属，如采样/IO/系统/校正/补偿/触发）：面板由模块描述符创建，
            // 宿主只搬运 JSON；类型无描述符或模块未贡献面板时保持空串（运行时回退出厂默认）。
            item.LoadParameters(config.ParametersJson, OnServoPressParametersChanged);

            return item;
        }

        /// <summary>由配置构建扫码枪配置行（编辑器取描述符默认值并回填字典）</summary>
        internal ScanSettingItemViewModel CreateScannerItem(ScanInstanceConfig config)
        {
            IScanPluginDescriptor? descriptor = ResolveScanDescriptor(config.TypeId);
            if (descriptor is null)
            {
                AppLogger.Warn($"扫码枪 {config.Name} 的类型 {config.TypeId} 无插件描述符，连接参数编辑不可用", "Setting", category: LogCategory.Config);
            }

            ScanSettingItemViewModel item = new(this, descriptor?.TypeId ?? config.TypeId, config.Name)
            {
                AutoStart = config.AutoStart,
                AutoReconnect = config.AutoReconnect,
                ReconnectIntervalSeconds = config.ReconnectIntervalSeconds,
                SupportsAutoScan = descriptor?.SupportsAutoScan ?? false,
                AutoScan = config.AutoScan,
                AutoScanCommand = config.AutoScanCommand,
                ScanTriggerIntervalMs = config.ScanTriggerIntervalMs,
                ScanTriggerTimeoutMs = config.ScanTriggerTimeoutMs,
                WedgeBurstIntervalMs = config.WedgeBurstIntervalMs,
                CodeRoutingMode = config.CodeRoutingMode,
            };
            if (descriptor is not null)
            {
                item.RebuildEditors(descriptor.ConnectionProperties);
                item.LoadValues(config.Settings);
            }

            return item;
        }

        /// <summary>由配置构建仪器配置行（编辑器取描述符默认值并回填字典）</summary>
        internal InstrumentSettingItemViewModel CreateInstrumentItem(InstrumentInstanceConfig config)
        {
            IInstrumentPluginDescriptor? descriptor = ResolveInstrumentDescriptor(config.TypeId);
            if (descriptor is null)
            {
                AppLogger.Warn($"仪器 {config.Name} 的类型 {config.TypeId} 无插件描述符，连接参数编辑不可用", "Setting", category: LogCategory.Config);
            }

            InstrumentSettingItemViewModel item = new(this, descriptor?.TypeId ?? config.TypeId, config.Name)
            {
                AutoStart = config.AutoStart,
                AutoReconnect = config.AutoReconnect,
                ReconnectIntervalSeconds = config.ReconnectIntervalSeconds,
            };
            if (descriptor is not null)
            {
                item.RebuildEditors(descriptor.ConnectionProperties);
                item.LoadValues(config.Settings);
            }

            return item;
        }

        internal AndroidDeviceSettingItemViewModel CreateAndroidDeviceItem(AndroidDeviceInstanceConfig config)
        {
            IAndroidDevicePluginDescriptor? descriptor = ResolveAndroidDeviceDescriptor(config.TypeId);
            AndroidDeviceSettingItemViewModel item = new(this, descriptor?.TypeId ?? config.TypeId, config.Name)
            {
                AutoStart = config.AutoStart,
                AutoReconnect = config.AutoReconnect,
                ReconnectIntervalSeconds = config.ReconnectIntervalSeconds,
            };
            if (descriptor is not null)
            {
                item.RebuildEditors(descriptor.ConnectionProperties);
                item.LoadValues(config.Settings);
            }
            return item;
        }

        internal IAndroidDevicePluginDescriptor? ResolveAndroidDeviceDescriptor(string? typeId)
            => string.IsNullOrWhiteSpace(typeId)
                ? null
                : _androidDevicePlugins.FirstOrDefault(x => string.Equals(x.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找采集器插件描述符（忽略大小写；未匹配返回 null）</summary>
        internal ICollectorPluginDescriptor? ResolveCollectorDescriptor(string? typeId)
            => string.IsNullOrWhiteSpace(typeId)
                ? null
                : _collectorPlugins.FirstOrDefault(d => string.Equals(d.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找伺服压机插件描述符（忽略大小写；未匹配返回 null）</summary>
        internal IServoPressPluginDescriptor? ResolveServoPressDescriptor(string? typeId)
            => string.IsNullOrWhiteSpace(typeId)
                ? null
                : _servoPressPlugins.FirstOrDefault(d => string.Equals(d.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>
        /// 按类型查找伺服压机参数面板（模块贡献面）：遍历已注册模块描述符，
        /// 由模块自行判定「本类别 + 本类型」是否归它管；无模块贡献时返回 null（宿主不渲染参数区）。
        /// </summary>
        /// <summary>按实例名从统一硬件注册表解析当前伺服压机设备（供参数面板从压机读取/写入压机）。</summary>
        internal IHardwareDevice? ResolveServoPressDevice(string instanceName)
        {
            if (_services?.GetService(typeof(IHardwareRegistry)) is not IHardwareRegistry registry
                || string.IsNullOrWhiteSpace(instanceName))
            {
                return null;
            }

            return registry.Get(HardwareCategory.ServoPress, instanceName);
        }

        internal IHardwareParametersPanel? CreateServoPressParametersPanel(string typeId)
        {
            if (_moduleRegistry is null || _services is null)
            {
                return null;
            }

            string category = nameof(HardwareCategory.ServoPress);
            foreach (ITestModuleDescriptor module in _moduleRegistry.Modules)
            {
                if (module.CreateHardwareParametersPanel(category, typeId, _services) is { } panel)
                {
                    return panel;
                }
            }

            return null;
        }

        /// <summary>参数面板标脏：清除上次保存的结果提示（面板任意编辑后回调）</summary>
        internal void OnServoPressParametersChanged() => ButtonState = SaveButtonState.Default;

        /// <summary>按类型标识查找 PLC 插件描述符（忽略大小写；未匹配返回 null）</summary>
        internal IPlcPluginDescriptor? ResolvePlcDescriptor(string? typeId)
            => string.IsNullOrWhiteSpace(typeId)
                ? null
                : _plcPlugins.FirstOrDefault(d => string.Equals(d.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找扫码枪插件描述符（忽略大小写；未匹配返回 null）</summary>
        internal IScanPluginDescriptor? ResolveScanDescriptor(string? typeId)
            => string.IsNullOrWhiteSpace(typeId)
                ? null
                : _scanPlugins.FirstOrDefault(d => string.Equals(d.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按类型标识查找仪器插件描述符（忽略大小写；未匹配返回 null）</summary>
        internal IInstrumentPluginDescriptor? ResolveInstrumentDescriptor(string? typeId)
            => string.IsNullOrWhiteSpace(typeId)
                ? null
                : _instrumentPlugins.FirstOrDefault(d => string.Equals(d.TypeId, typeId, StringComparison.OrdinalIgnoreCase));

        /// <summary>按采集器实例名称查找其插件描述符（未匹配返回 null）</summary>
        private ICollectorPluginDescriptor? ResolveCollectorDescriptorByCollectorName(string? collectorName)
        {
            CollectorSettingItemViewModel? collector = Collectors.FirstOrDefault(c =>
                string.Equals(c.Name, collectorName, StringComparison.OrdinalIgnoreCase));
            return collector is null ? null : ResolveCollectorDescriptor(collector.TypeId);
        }

        /// <summary>
        /// 按名称解析采集器引用（空/无效回退第一个可用采集器；无可用采集器返回空串）。
        /// allowed 非 null 时只在该类型集合内查找/回退；空集 = 模块不使用采集器 → 返回空串
        /// （不得回退首实例：切换测试类型后残留的旧绑定否则会被回填并重新落盘）。
        /// </summary>
        internal string ResolveCollectorName(string? name, IReadOnlySet<string>? allowed = null)
        {
            if (allowed is { Count: 0 })
            {
                return string.Empty;
            }

            IEnumerable<CollectorSettingItemViewModel> candidates =
                allowed is null ? Collectors : Collectors.Where(c => allowed.Contains(c.TypeId));
            return candidates.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase))?.Name
                   ?? candidates.FirstOrDefault()?.Name
                   ?? string.Empty;
        }

        /// <summary>
        /// 按名称解析 PLC 引用（空/无效回退第一个可用 PLC；无可用 PLC 返回空串）。
        /// allowed 非 null 时只在该类型集合内查找/回退；空集 = 模块不使用 PLC → 返回空串。
        /// </summary>
        internal string ResolvePlcName(string? name, IReadOnlySet<string>? allowed = null)
        {
            if (allowed is { Count: 0 })
            {
                return string.Empty;
            }

            IEnumerable<PlcSettingItemViewModel> candidates =
                allowed is null ? Plcs : Plcs.Where(p => allowed.Contains(p.TypeId));
            return candidates.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Name
                   ?? candidates.FirstOrDefault()?.Name
                   ?? string.Empty;
        }

        /// <summary>按名称解析工位采集器引用（按本工位模块能力过滤；模块不使用采集器 → 空串）</summary>
        internal string ResolveStationCollectorName(StationSettingItemViewModel station, string? name)
            => ResolveCollectorName(name, ResolveStationModule(station.ModuleId)?.Capabilities?.AllowedCollectorTypeIds);

        /// <summary>按名称解析工位 PLC 引用（按本工位模块能力过滤；模块不使用 PLC → 空串）</summary>
        internal string ResolveStationPlcName(StationSettingItemViewModel station, string? name)
            => ResolvePlcName(name, ResolveStationModule(station.ModuleId)?.Capabilities?.AllowedPlcTypeIds);

        /// <summary>
        /// 按名称解析工位伺服压机引用（按本工位模块能力过滤）。与 PLC 同构：空/无效回退本模块
        /// 允许的第一个压机实例（否则工位下拉有选项、选中项却始终为空）；无可用实例或
        /// 模块不使用压机（能力空集）时返回空串（运行时回退 PLC 路径）。
        /// </summary>
        internal string ResolveStationServoPressName(StationSettingItemViewModel station, string? name)
        {
            IReadOnlySet<string>? allowed = ResolveStationModule(station.ModuleId)?.Capabilities?.AllowedServoPressTypeIds;
            if (allowed is { Count: 0 })
            {
                return string.Empty;
            }

            IEnumerable<ServoPressSettingItemViewModel> candidates =
                allowed is null ? ServoPresses : ServoPresses.Where(p => allowed.Contains(p.TypeId));
            return candidates.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Name
                   ?? candidates.FirstOrDefault()?.Name
                   ?? string.Empty;
        }

        /// <summary>按名称解析扫码枪绑定（空/无效回退未绑定空串；不自动绑定）</summary>
        internal string ResolveScannerName(string? name)
            => string.IsNullOrWhiteSpace(name)
                ? string.Empty
                : Scanners.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase))?.Name
                  ?? string.Empty;

        internal string ResolveStationAndroidDeviceName(StationSettingItemViewModel station, string? name)
        {
            ModuleCapabilities? caps = ResolveStationModule(station.ModuleId)?.Capabilities;
            if (caps?.AllowedAndroidDeviceTypeIds is not { Count: > 0 })
            {
                return string.Empty;
            }
            return AndroidDevices.FirstOrDefault(a =>
                string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)
                && caps.IsAndroidDeviceTypeAllowed(a.TypeId))?.Name ?? string.Empty;
        }

        internal string GetInstrumentTypeDisplay(string? instrumentName)
        {
            InstrumentSettingItemViewModel? instrument = Instruments.FirstOrDefault(i =>
                string.Equals(i.Name, instrumentName, StringComparison.OrdinalIgnoreCase));
            if (instrument is null)
            {
                return string.Empty;
            }

            IInstrumentPluginDescriptor? descriptor = ResolveInstrumentDescriptor(instrument.TypeId);
            return descriptor is null
                ? instrument.TypeId
                : LanguageManager.Instance[descriptor.DisplayNameKey];
        }

        /// <summary>
        /// 按名称解析工位仪器绑定（按本工位模块能力过滤）：指定名称对应实例存在且类型允许时取其名；
        /// 否则回退本工位模块允许的第一个仪器；模块能力空集/无可用实例时返回空串（不绑定）。
        /// </summary>
        internal string ResolveStationInstrumentName(StationSettingItemViewModel station, string? name)
        {
            ModuleCapabilities? caps = ResolveStationModule(station.ModuleId)?.Capabilities;
            IReadOnlySet<string>? allowed = caps?.AllowedInstrumentTypeIds;

            if (!string.IsNullOrWhiteSpace(name))
            {
                InstrumentSettingItemViewModel? matched = Instruments.FirstOrDefault(i =>
                    string.Equals(i.Name, name, StringComparison.OrdinalIgnoreCase)
                    && (caps is null || caps.IsInstrumentTypeAllowed(i.TypeId)));
                if (matched is not null)
                {
                    return matched.Name;
                }
            }

            return Instruments.FirstOrDefault(i => IsTypeAllowed(i.TypeId, allowed))?.Name ?? string.Empty;
        }

        internal static string GetDefaultNamePrefix(string resourceKey, string fallback)
        {
            string prefix = LanguageManager.Instance[resourceKey];
            return string.IsNullOrWhiteSpace(prefix) ? fallback : prefix;
        }

        /// <summary>生成 {前缀}-{n} 形式的唯一名称（忽略大小写比较，n 从 1 递增）</summary>
        internal static string GenerateUniqueName(string prefix, IEnumerable<string> existingNames)
        {
            HashSet<string> names = new(existingNames, StringComparer.OrdinalIgnoreCase);
            for (int n = 1; ; n++)
            {
                string candidate = $"{prefix}-{n}";
                if (names.Add(candidate))
                {
                    return candidate;
                }
            }
        }

        #endregion

        #region 分区协调（工位回退 / 设备清单刷新）

        /// <summary>采集器删除后：引用被删实例的工位回退本模块允许的第一个采集器（含默认通道重建；模块不使用采集器则清空）</summary>
        internal void FallBackStationsCollector(string removedName)
        {
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.CollectorName, removedName, StringComparison.OrdinalIgnoreCase))
                {
                    station.SetCollectorNameCore(ResolveStationCollectorName(station, null));
                    RefreshStationChannels(station);
                }
            }
        }

        /// <summary>PLC 删除后：引用被删实例的工位回退本模块允许的第一个 PLC（模块不使用 PLC 则清空）</summary>
        internal void FallBackStationsPlc(string removedName)
        {
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.PlcName, removedName, StringComparison.OrdinalIgnoreCase))
                {
                    station.SetPlcNameCore(ResolveStationPlcName(station, null));
                }
            }
        }

        /// <summary>伺服压机删除后：引用被删实例的工位回退本模块允许的第一个压机（无则清空，运行时走 PLC 回退路径）</summary>
        internal void FallBackStationsServoPress(string removedName)
        {
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.ServoPressName, removedName, StringComparison.OrdinalIgnoreCase))
                {
                    station.SetServoPressNameCore(ResolveStationServoPressName(station, null));
                }
            }
        }

        /// <summary>
        /// 给「模块允许使用压机但尚未绑定」的工位补上第一个可用实例：
        /// 新增压机实例后调用，避免工位下拉有选项、选中项却始终为空（与 PLC 改型后的补默认同构）。
        /// </summary>
        internal void FillUnboundStationsServoPress()
        {
            if (_suppressLinkage)
            {
                return;
            }

            foreach (StationSettingItemViewModel station in Stations)
            {
                ModuleCapabilities? caps = ResolveStationModule(station.ModuleId)?.Capabilities;
                if (string.IsNullOrEmpty(station.ServoPressName) && caps?.AllowedServoPressTypeIds is { Count: > 0 })
                {
                    station.SetServoPressNameCore(ResolveStationServoPressName(station, null));
                }
            }
        }

        /// <summary>扫码枪删除后：绑定该枪的工位回退未绑定（空）</summary>
        internal void FallBackStationsScanner(string removedName)
        {
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.ScannerName, removedName, StringComparison.OrdinalIgnoreCase))
                {
                    station.SetScannerNameCore(string.Empty);
                }
            }
        }

        /// <summary>仪器删除后：绑定被删实例的工位回退本模块允许的第一个仪器（无则清空）</summary>
        internal void FallBackStationsInstrument(string removedName)
        {
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.InstrumentName, removedName, StringComparison.OrdinalIgnoreCase))
                {
                    station.SetInstrumentNameCore(ResolveStationInstrumentName(station, null));
                }
            }
        }

        internal void FallBackStationsAndroidDevice(string removedName)
        {
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.AndroidDeviceName, removedName, StringComparison.OrdinalIgnoreCase))
                {
                    station.SetAndroidDeviceNameCore(string.Empty);
                }
            }
        }

        /// <summary>设备集合变化后：按各工位模块能力刷新全部工位的可选设备实例清单</summary>
        internal void RefreshAllStationDeviceOptions()
        {
            foreach (StationSettingItemViewModel station in Stations)
            {
                RefreshStationDeviceOptions(station);
            }
        }

        /// <summary>是否存在其他 USB 扫码枪实例（USB 底层为全局键盘钩子，仅允许创建一个）</summary>
        internal bool HasOtherUsbScanner(ScanSettingItemViewModel self)
            => Scanners.Any(s => !ReferenceEquals(s, self)
                && string.Equals(s.TypeId, HardwareDeviceTypes.ScanUsb, StringComparison.Ordinal));

        #endregion

        #region 编辑联动（名称同步 / 通道重建）

        /// <summary>采集器改名：同步工位引用（仅改引用不回写 item，避免联动环）</summary>
        internal void OnCollectorNameChanged(string oldName, string newName)
        {
            _collectorSection.RebuildNames();
            if (_suppressLinkage)
            {
                return;
            }

            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.CollectorName, oldName, StringComparison.Ordinal))
                {
                    station.SetCollectorNameCore(newName);
                }
            }
        }

        /// <summary>采集器类型变更：C2A4 卡自动错开从站号；引用该实例的工位按其新描述符重建通道下拉</summary>
        internal void OnCollectorTypeChanged(CollectorSettingItemViewModel collector)
        {
            if (_suppressLinkage)
            {
                return;
            }

            AssignUnusedC2A4SlaveId(collector);

            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.CollectorName, collector.Name, StringComparison.OrdinalIgnoreCase))
                {
                    RefreshStationChannels(station);
                }
            }
        }

        /// <summary>
        /// C2A4 采集卡录入防撞：新增/切类型后「从站号」若与其它 C2A4 采集器重复，改为最小未占用正整数。
        /// 实际编址由 <c>C2A4BusCoordinator</c> 统一分配（配置值只决定拼接/启动顺序），
        /// 此处仅避免多卡全落在默认值 1 上、日志与界面看不出卡的先后。
        /// 加载既有配置时不调用（不静默改写用户已保存的值）。
        /// </summary>
        internal void AssignUnusedC2A4SlaveId(CollectorSettingItemViewModel collector)
        {
            if (!string.Equals(collector.TypeId, HardwareDeviceTypes.C2A4, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            ConnectionPropertyEditorViewModel? editor = FindSlaveIdEditor(collector);
            if (editor is null || !int.TryParse(editor.Value, out int current) || current < 1)
            {
                return;
            }

            var used = new HashSet<int>();
            foreach (CollectorSettingItemViewModel other in Collectors)
            {
                if (ReferenceEquals(other, collector)
                    || !string.Equals(other.TypeId, HardwareDeviceTypes.C2A4, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ConnectionPropertyEditorViewModel? otherEditor = FindSlaveIdEditor(other);
                if (otherEditor is not null && int.TryParse(otherEditor.Value, out int value) && value >= 1)
                {
                    used.Add(value);
                }
            }

            if (!used.Contains(current))
            {
                return;
            }

            int candidate = 1;
            while (used.Contains(candidate))
            {
                candidate++;
            }

            editor.Value = candidate.ToString();
        }

        /// <summary>取采集器参数行中的「从站号」编辑器（非 C2A4 或无该参数返回 null）</summary>
        private static ConnectionPropertyEditorViewModel? FindSlaveIdEditor(CollectorSettingItemViewModel collector)
            => collector.SettingsEditors.FirstOrDefault(
                e => string.Equals(e.Key, "SlaveId", StringComparison.Ordinal));

        /// <summary>PLC 改名：同步工位引用（仅改引用不回写 item）</summary>
        internal void OnPlcNameChanged(string oldName, string newName)
        {
            _plcSection.RebuildNames();
            if (_suppressLinkage)
            {
                return;
            }

            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.PlcName, oldName, StringComparison.Ordinal))
                {
                    station.SetPlcNameCore(newName);
                }
            }
        }

        /// <summary>
        /// PLC 类型变更：重建各工位可选 PLC 清单；引用该实例的工位若新类型不在其模块允许集内，
        /// 回退本模块允许的第一个 PLC（无则清空）并提示；模块限定 PLC 类型但工位尚未绑定的，
        /// 按加载期同款回退规则补上第一个可用实例（否则下拉有选项、选中项却始终为空）。
        /// </summary>
        internal void OnPlcTypeChanged(PlcSettingItemViewModel plc)
        {
            RefreshAllStationDeviceOptions();
            if (_suppressLinkage)
            {
                return;
            }

            bool anyCleared = false;
            foreach (StationSettingItemViewModel station in Stations)
            {
                ModuleCapabilities? caps = ResolveStationModule(station.ModuleId)?.Capabilities;

                // 引用了本实例的工位：改型后不再被模块允许 → 回退本模块允许的第一个（无则清空）
                if (string.Equals(station.PlcName, plc.Name, StringComparison.OrdinalIgnoreCase))
                {
                    if (IsBindingAllowed(station.PlcName, Plcs.Select(p => (p.Name, p.TypeId)), caps?.AllowedPlcTypeIds))
                    {
                        continue;
                    }

                    station.SetPlcNameCore(ResolveStationPlcName(station, null));
                    anyCleared = true;
                    continue;
                }

                // 模块限定 PLC 类型（白名单非空）而工位仍未绑定：本实例改型后出现了可用项，
                // 按加载期回退规则补上，避免下拉重建后选中项为空、工位依旧「绑不上」。
                if (string.IsNullOrEmpty(station.PlcName) && caps?.AllowedPlcTypeIds is { Count: > 0 })
                {
                    station.SetPlcNameCore(ResolveStationPlcName(station, null));
                }
            }

            if (anyCleared)
            {
                _notification.Warning(string.Format(
                    LanguageManager.Instance["HSW_ModuleBindingCleared"], LanguageManager.Instance["HSW_StationPlc"]));
            }
        }

        /// <summary>伺服压机改名：重建工位可选压机清单并同步工位引用（仅改引用不回写 item，避免联动环）</summary>
        internal void OnServoPressNameChanged(string oldName, string newName)
        {
            _servoPressSection.RebuildNames();
            if (_suppressLinkage)
            {
                return;
            }

            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.ServoPressName, oldName, StringComparison.Ordinal))
                {
                    station.SetServoPressNameCore(newName);
                }
            }
        }

        /// <summary>
        /// 伺服压机类型变更：重建各工位可选压机清单；引用该实例的工位若新类型不在其模块允许集内，
        /// 回退本模块允许的第一个压机（无则清空）并提示；模块限定压机类型但工位尚未绑定的，
        /// 按加载期同款回退规则补上第一个可用实例（与 OnPlcTypeChanged 同构）。
        /// </summary>
        internal void OnServoPressTypeChanged(ServoPressSettingItemViewModel servoPress)
        {
            RefreshAllStationDeviceOptions();
            if (_suppressLinkage)
            {
                return;
            }

            bool anyCleared = false;
            foreach (StationSettingItemViewModel station in Stations)
            {
                ModuleCapabilities? caps = ResolveStationModule(station.ModuleId)?.Capabilities;

                if (string.Equals(station.ServoPressName, servoPress.Name, StringComparison.OrdinalIgnoreCase))
                {
                    if (IsBindingAllowed(station.ServoPressName, ServoPresses.Select(p => (p.Name, p.TypeId)), caps?.AllowedServoPressTypeIds))
                    {
                        continue;
                    }

                    station.SetServoPressNameCore(ResolveStationServoPressName(station, null));
                    anyCleared = true;
                    continue;
                }

                if (string.IsNullOrEmpty(station.ServoPressName) && caps?.AllowedServoPressTypeIds is { Count: > 0 })
                {
                    station.SetServoPressNameCore(ResolveStationServoPressName(station, null));
                }
            }

            if (anyCleared)
            {
                _notification.Warning(string.Format(
                    LanguageManager.Instance["HSW_ModuleBindingCleared"], LanguageManager.Instance["HSW_StationServoPress"]));
            }
        }

        /// <summary>扫码枪改名：同步工位绑定引用（仅改引用不回写 item，避免联动环）</summary>
        internal void OnScannerNameChanged(string oldName, string newName)
        {
            _scanSection.RebuildNames();
            if (_suppressLinkage)
            {
                return;
            }

            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.ScannerName, oldName, StringComparison.Ordinal))
                {
                    station.SetScannerNameCore(newName);
                }
            }
        }

        /// <summary>仪器改名：重建各工位可选仪器清单并同步工位绑定引用（仅改引用不回写 item，避免联动环）</summary>
        internal void OnInstrumentNameChanged(string oldName, string newName)
        {
            RefreshAllStationDeviceOptions();
            if (_suppressLinkage)
            {
                return;
            }

            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.InstrumentName, oldName, StringComparison.Ordinal))
                {
                    station.SetInstrumentNameCore(newName);
                }
            }
        }

        /// <summary>
        /// 仪器类型变更：重建各工位可选仪器清单；引用该实例的工位若新类型不在其模块允许集内，
        /// 回退本模块允许的第一个仪器（无则清空）并提示。
        /// </summary>
        internal void OnInstrumentTypeChanged(InstrumentSettingItemViewModel instrument)
        {
            RefreshAllStationDeviceOptions();
            if (_suppressLinkage)
            {
                return;
            }

            bool anyCleared = false;
            foreach (StationSettingItemViewModel station in Stations)
            {
                ModuleCapabilities? caps = ResolveStationModule(station.ModuleId)?.Capabilities;
                if (!string.Equals(station.InstrumentName, instrument.Name, StringComparison.OrdinalIgnoreCase)
                    || IsBindingAllowed(station.InstrumentName, Instruments.Select(i => (i.Name, i.TypeId)), caps?.AllowedInstrumentTypeIds))
                {
                    continue;
                }

                station.SetInstrumentNameCore(ResolveStationInstrumentName(station, null));
                anyCleared = true;
            }

            if (anyCleared)
            {
                _notification.Warning(string.Format(
                    LanguageManager.Instance["HSW_ModuleBindingCleared"], LanguageManager.Instance["HSW_StationInstrument"]));
            }
        }

        internal void OnAndroidDeviceNameChanged(string oldName, string newName)
        {
            RefreshAllStationDeviceOptions();
            if (_suppressLinkage) return;
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (string.Equals(station.AndroidDeviceName, oldName, StringComparison.Ordinal))
                {
                    station.SetAndroidDeviceNameCore(newName);
                }
            }
        }

        internal void OnAndroidDeviceTypeChanged(AndroidDeviceSettingItemViewModel androidDevice)
        {
            RefreshAllStationDeviceOptions();
            if (_suppressLinkage) return;
            bool anyCleared = false;
            foreach (StationSettingItemViewModel station in Stations)
            {
                if (!string.Equals(station.AndroidDeviceName, androidDevice.Name, StringComparison.OrdinalIgnoreCase)
                    || !IsAndroidBindingAllowed(station.AndroidDeviceName,
                        AndroidDevices.Select(a => (a.Name, a.TypeId)),
                        ResolveStationModule(station.ModuleId)?.Capabilities))
                {
                    continue;
                }
                station.SetAndroidDeviceNameCore(string.Empty);
                anyCleared = true;
            }
            if (anyCleared)
            {
                _notification.Warning(string.Format(
                    LanguageManager.Instance["HSW_ModuleBindingCleared"], LanguageManager.Instance["HSW_StationAndroidDevice"]));
            }
        }

        /// <summary>工位更换采集器：按其描述符重建通道勾选（有效选择保留，否则回退默认通道）</summary>
        internal void OnStationCollectorChanged(StationSettingItemViewModel station)
        {
            if (_suppressLinkage)
            {
                return;
            }

            RefreshStationChannels(station);
        }

        /// <summary>
        /// 工位切换模块：刷新能力过滤后的设备实例清单；若已绑定的采集器/PLC/扫码枪/仪器类型
        /// 不在新模块允许集内则清空该绑定并提示（复用 _suppressLinkage 抑制回调环）。
        /// 旧模块的专属参数段同时清空：切换测试类型后不得随新配置一起落盘。
        /// </summary>
        internal void OnStationModuleChanged(StationSettingItemViewModel station)
        {
            if (_suppressLinkage)
            {
                return;
            }

            ModuleCapabilities? caps = ResolveStationModule(station.ModuleId)?.Capabilities;
            List<string> clearedLabels = ClearStationBindingsNotAllowed(station, caps);

            // 模块专属参数段（ModuleSectionJson）属于旧模块：新模块读取自己的段类型，旧段已无意义
            station.ModuleSectionJson = null;

            RefreshStationChannels(station);
            RefreshStationDeviceOptions(station);
            InitializeStationModulePanel(station);

            if (clearedLabels.Count > 0)
            {
                _notification.Warning(string.Format(
                    LanguageManager.Instance["HSW_ModuleBindingCleared"], string.Join("、", clearedLabels)));
            }
        }

        /// <summary>
        /// 按工位当前模块创建/重建工位设置面板并载入现有模块段（无面板的模块回退默认硬件模板）。
        /// </summary>
        internal void InitializeStationModulePanel(StationSettingItemViewModel station)
        {
            ITestModuleDescriptor? module = ResolveStationModule(station.ModuleId);
            object? panelObject = module?.CreateStationSettingsPanel(station, _services ?? EmptyServiceProvider.Instance);
            if (panelObject is not IStationSettingsPanel panel)
            {
                station.SetModuleSettingsPanel(null);
                return;
            }

            panel.Load(
                new StationHardwareConfig { ModuleSectionJson = station.ModuleSectionJson },
                station,
                () => OnStationModulePanelChanged(station));
            station.SetModuleSettingsPanel(panelObject);
        }

        /// <summary>模块面板编辑回调：将当前面板值序列化回工位段，保证校验/保存读取到最新值。</summary>
        internal void OnStationModulePanelChanged(StationSettingItemViewModel station)
        {
            if (station.SettingsPanel is not IStationSettingsPanel panel)
            {
                return;
            }

            station.ModuleSectionJson = panel
                .WriteTo(new StationHardwareConfig { ModuleSectionJson = station.ModuleSectionJson })
                .ModuleSectionJson;
        }

        /// <summary>
        /// 按模块能力清空工位不被允许的硬件绑定（采集器/PLC/扫码枪/仪器），返回被清空的配置项标签。
        /// 交互切换模块与保存前兜底共用：保证「切换测试类型后旧模块设置被清空」不被后续保存路径重新写盘。
        /// </summary>
        internal List<string> ClearStationBindingsNotAllowed(StationSettingItemViewModel station, ModuleCapabilities? caps)
        {
            List<string> clearedLabels = [];

            if (!IsBindingAllowed(station.CollectorName, Collectors.Select(c => (c.Name, c.TypeId)), caps?.AllowedCollectorTypeIds))
            {
                station.SetCollectorNameCore(string.Empty);
                clearedLabels.Add(LanguageManager.Instance["HSW_StationCollector"]);
            }

            if (!IsBindingAllowed(station.PlcName, Plcs.Select(p => (p.Name, p.TypeId)), caps?.AllowedPlcTypeIds))
            {
                station.SetPlcNameCore(string.Empty);
                clearedLabels.Add(LanguageManager.Instance["HSW_StationPlc"]);
            }

            if (!IsBindingAllowed(station.ScannerName, Scanners.Select(s => (s.Name, s.TypeId)), caps?.AllowedScanTypeIds))
            {
                station.SetScannerNameCore(string.Empty);
                clearedLabels.Add(LanguageManager.Instance["HSW_StationScanner"]);
            }

            if (!IsBindingAllowed(station.InstrumentName, Instruments.Select(i => (i.Name, i.TypeId)), caps?.AllowedInstrumentTypeIds))
            {
                station.SetInstrumentNameCore(string.Empty);
                clearedLabels.Add(LanguageManager.Instance["HSW_StationInstrument"]);
            }

            if (!IsBindingAllowed(station.ServoPressName, ServoPresses.Select(p => (p.Name, p.TypeId)), caps?.AllowedServoPressTypeIds))
            {
                station.SetServoPressNameCore(string.Empty);
                clearedLabels.Add(LanguageManager.Instance["HSW_StationServoPress"]);
            }

            if (!IsAndroidBindingAllowed(station.AndroidDeviceName, AndroidDevices.Select(a => (a.Name, a.TypeId)), caps))
            {
                station.SetAndroidDeviceNameCore(string.Empty);
                clearedLabels.Add(LanguageManager.Instance["HSW_StationAndroidDevice"]);
            }

            return clearedLabels;
        }

        /// <summary>
        /// 按工位绑定模块的硬件能力过滤，重建本工位可选的采集器/仪器/PLC/伺服压机/扫码枪实例名称清单，
        /// 并刷新各行显隐（统一按能力声明驱动：仅显示测试类型必须的硬件配置项）。
        /// </summary>
        internal void RefreshStationDeviceOptions(StationSettingItemViewModel station)
        {
            ITestModuleDescriptor? module = ResolveStationModule(station.ModuleId);
            ModuleCapabilities? caps = module?.Capabilities;

            ReplaceOptions(station.AvailableCollectors,
                Collectors.Where(c => IsTypeAllowed(c.TypeId, caps?.AllowedCollectorTypeIds)).Select(c => c.Name));
            ReplaceOptions(station.AvailableInstruments,
                Instruments.Where(i => IsTypeAllowed(i.TypeId, caps?.AllowedInstrumentTypeIds)).Select(i => i.Name));
            ReplaceOptions(station.AvailablePlcs,
                Plcs.Where(p => IsTypeAllowed(p.TypeId, caps?.AllowedPlcTypeIds)).Select(p => p.Name));
            ReplaceOptions(station.AvailableServoPresses,
                ServoPresses.Where(p => IsTypeAllowed(p.TypeId, caps?.AllowedServoPressTypeIds)).Select(p => p.Name));
            ReplaceOptions(station.AvailableAndroidDevices,
                caps?.AllowedAndroidDeviceTypeIds is { Count: > 0 }
                    ? AndroidDevices.Where(a => caps.IsAndroidDeviceTypeAllowed(a.TypeId)).Select(a => a.Name)
                    : []);

            // 扫码枪保留首项空串（未绑定）语义
            ReplaceOptions(station.AvailableScanners,
                new[] { string.Empty }
                    .Concat(Scanners
                        .Where(s => IsTypeAllowed(s.TypeId, caps?.AllowedScanTypeIds))
                        .Select(s => s.Name)));

            station.ApplyVisibility(caps, module?.DataSources.Count > 0);
            station.RefreshInstrumentTypeDisplay();
        }

        /// <summary>类型是否允许（允许集 null = 不限制）</summary>
        private static bool IsTypeAllowed(string typeId, IReadOnlySet<string>? allowed)
            => allowed is null || allowed.Contains(typeId, StringComparer.OrdinalIgnoreCase);

        /// <summary>已绑定实例是否仍允许（空绑定或实例已不在集合内 → 视为可，交由名称回退机制处理）</summary>
        private static bool IsBindingAllowed(string boundName, IEnumerable<(string Name, string TypeId)> items, IReadOnlyCollection<string>? allowed)
        {
            if (string.IsNullOrEmpty(boundName) || allowed is null)
            {
                return true;
            }

            foreach ((string name, string typeId) in items)
            {
                if (string.Equals(name, boundName, StringComparison.OrdinalIgnoreCase))
                {
                    return allowed.Any(allowedType => string.Equals(allowedType, typeId, StringComparison.OrdinalIgnoreCase));
                }
            }

            return true;
        }

        private static bool IsAndroidBindingAllowed(
            string boundName,
            IEnumerable<(string Name, string TypeId)> items,
            ModuleCapabilities? capabilities)
        {
            if (string.IsNullOrEmpty(boundName))
            {
                return true;
            }
            if (capabilities?.ShowsAndroidDevice != true)
            {
                return false;
            }

            foreach ((string name, string typeId) in items)
            {
                if (string.Equals(name, boundName, StringComparison.OrdinalIgnoreCase))
                {
                    return capabilities.IsAndroidDeviceTypeAllowed(typeId);
                }
            }

            return false;
        }

        /// <summary>差异刷下拉选项：仅移除失效项与追加新增项，绝不触碰当前选中项（避免 TwoWay 回写清空绑定）。</summary>
        private static void ReplaceOptions(ObservableCollection<string> target, IEnumerable<string> values)
        {
            List<string> wanted = values.ToList();

            for (int i = target.Count - 1; i >= 0; i--)
            {
                if (!wanted.Contains(target[i], StringComparer.Ordinal))
                {
                    target.RemoveAt(i);
                }
            }

            foreach (string value in wanted)
            {
                if (!target.Contains(value, StringComparer.Ordinal))
                {
                    target.Add(value);
                }
            }
        }

        /// <summary>
        /// 工位通道勾选变更：按列表顺序重建工位选定通道列表（重建期间抑制），
        /// 并按物理量类别重排（编码器/角度 → X 主轴，模拟量/扭矩 → Y 力值）。
        /// 此处不补足：选定列表必须与勾选项一致，补足只在加载/绑定解析时做。
        /// </summary>
        internal void OnStationChannelSelectionChanged(StationSettingItemViewModel station)
        {
            if (_suppressChannelLinkage)
            {
                return;
            }

            IReadOnlyList<ChannelDescriptor> channels =
                ResolveCollectorDescriptorByCollectorName(station.CollectorName)?.Channels ?? [];
            station.SetSelectedChannelsCore(StationChannelResolver.SortByQuantity(
                station.ChannelSelections.Where(c => c.IsSelected).Select(c => c.Id), channels));
        }

        /// <summary>
        /// 按工位当前采集器的描述符重建通道勾选列表并规范化选择（过滤去重 + 补足至 2）。
        /// 模块未声明采集通道角色（如绝缘耐压）或未绑定采集器时清空勾选，不补默认通道
        /// （否则切换测试类型后旧通道选择会被回填并重新落盘）。
        /// </summary>
        internal void RefreshStationChannels(StationSettingItemViewModel station)
        {
            ITestModuleDescriptor? module = ResolveStationModule(station.ModuleId);
            bool usesChannels = module is null || module.Capabilities.UsesCollectorChannels;
            IReadOnlyList<ChannelDescriptor> channels = usesChannels
                ? ResolveCollectorDescriptorByCollectorName(station.CollectorName)?.Channels ?? []
                : [];
            List<string> selected = ResolveChannelSelections(channels, station.SelectedChannels);

            _suppressChannelLinkage = true;
            try
            {
                station.ChannelSelections.Clear();
                foreach (ChannelDescriptor channel in channels)
                {
                    station.ChannelSelections.Add(new ChannelSelectionItemViewModel(this, station, channel.Id,
                        LanguageManager.Instance[channel.DisplayNameKey],
                        selected.Contains(channel.Id, StringComparer.OrdinalIgnoreCase)));
                }

                station.SetSelectedChannelsCore(selected);
            }
            finally
            {
                _suppressChannelLinkage = false;
            }
        }

        /// <summary>
        /// 通道选择规范化：规范 Id 化/去重、不足 2 个时补足，并按物理量类别排序
        /// （编码器/角度 → X 主轴，模拟量/扭矩 → Y 力值，规则见 <see cref="StationChannelResolver"/>）。
        /// 与工位编排 StationOrchestrator.ResolveChannels 同源。
        /// </summary>
        private static List<string> ResolveChannelSelections(
            IReadOnlyList<ChannelDescriptor> channels, IEnumerable<string>? selected)
            => StationChannelResolver.Resolve(selected?.ToList(), channels);

        #endregion
    }
}
