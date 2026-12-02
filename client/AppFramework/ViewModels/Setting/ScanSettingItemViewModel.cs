using System.Collections.ObjectModel;
using System.ComponentModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Scan.Plugins;
using AppFramework.UI.Notifications;
using ReactiveUI;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 单个扫码枪实例配置行（硬件设置页扫码枪列表项）：
    /// 名称/类型/自启动/取码方式可编辑，连接参数按插件描述符构建动态表单；修改时触发宿主联动。
    /// </summary>
    public class ScanSettingItemViewModel : ViewModelBase, IHardwareConnectionSettingItem
    {
        private readonly HardwareSettingViewModel _host;
        private string _name = string.Empty;
        private string _typeId = string.Empty;
        private bool _autoStart = true;
        private bool _autoReconnect;
        private int _reconnectIntervalSeconds;
        private bool _supportsAutoScan;
        private bool _autoScan;
        private string _autoScanCommand = string.Empty;
        private int _scanTriggerIntervalMs = 1000;
        private int _scanTriggerTimeoutMs;
        private int _wedgeBurstIntervalMs = 100;
        private ScanCodeRoutingMode _codeRoutingMode = ScanCodeRoutingMode.IdentifySwitch;

        public ScanSettingItemViewModel(HardwareSettingViewModel host, string typeId, string name)
        {
            _host = host;
            _typeId = typeId;
            _name = name;
        }

        /// <summary>扫码枪名称（全局唯一，注册到硬件注册表的唯一标识；修改时同步工位绑定）</summary>
        public string Name
        {
            get => _name;
            set
            {
                if (value == _name)
                {
                    return;
                }

                string oldName = _name;
                this.RaiseAndSetIfChanged(ref _name, value);
                _host.OnScannerNameChanged(oldName, value);
            }
        }

        /// <summary>插件类型标识（下拉选择；切换时重建参数编辑器，同名键保留已填值）</summary>
        public string TypeId
        {
            get => _typeId;
            set
            {
                if (value == _typeId)
                {
                    return;
                }

                // USB 扫码枪底层为全局键盘钩子：全工程仅允许一个实例，
                // 切换到 USB 且已存在其他 USB 扫码枪时拒绝并还原下拉显示
                if (string.Equals(value, HardwareDeviceTypes.ScanUsb, StringComparison.Ordinal)
                    && _host.HasOtherUsbScanner(this))
                {
                    AppMessage.Warning(LanguageManager.Instance["HSW_ValidationUsbScannerLimit"]);
                    this.RaisePropertyChanged();
                    return;
                }

                this.RaiseAndSetIfChanged(ref _typeId, value);
                // 「出码判定间隔」设置块只对 USB 键盘仿真枪有意义，随类型切换刷新可见性
                this.RaisePropertyChanged(nameof(IsKeyboardWedge));

                Dictionary<string, string> previousValues = AllEditors.ToDictionary(e => e.Key, e => e.Value);
                IScanPluginDescriptor? descriptor = _host.ResolveScanDescriptor(value);
                SettingsEditors.Clear();
                AutoScanTriggerEditors.Clear();
                if (descriptor is not null)
                {
                    RebuildEditors(descriptor.ConnectionProperties);
                    foreach (ConnectionPropertyEditorViewModel editor in AllEditors)
                    {
                        if (previousValues.TryGetValue(editor.Key, out string? previous))
                        {
                            editor.Value = previous;
                        }
                    }
                }

                // 自动扫码能力随插件类型声明刷新（USB 等不支持时设置块隐藏）
                SupportsAutoScan = descriptor?.SupportsAutoScan ?? false;
            }
        }

        /// <summary>自启动（应用启动后自动连接；关闭后在设备主页手动连接）</summary>
        public bool AutoStart
        {
            get => _autoStart;
            set => this.RaiseAndSetIfChanged(ref _autoStart, value);
        }

        /// <summary>自动重连（未连接时由统一重连服务按间隔尝试重新连接）</summary>
        public bool AutoReconnect
        {
            get => _autoReconnect;
            set => this.RaiseAndSetIfChanged(ref _autoReconnect, value);
        }

        /// <summary>自动重连间隔秒（0 = 指数退避：1s 起步倍增，封顶 60s）</summary>
        public int ReconnectIntervalSeconds
        {
            get => _reconnectIntervalSeconds;
            set => this.RaiseAndSetIfChanged(ref _reconnectIntervalSeconds, value);
        }

        public double ReconnectIntervalMinimum
            => ConfigRangeResolver.FindAttribute(typeof(ScanInstanceConfig), nameof(ScanInstanceConfig.ReconnectIntervalSeconds))?.Minimum ?? double.MinValue;

        public double ReconnectIntervalMaximum
            => ConfigRangeResolver.FindAttribute(typeof(ScanInstanceConfig), nameof(ScanInstanceConfig.ReconnectIntervalSeconds))?.Maximum ?? double.MaxValue;

        /// <summary>当前插件是否声明支持自动扫码（false 时隐藏自动扫码设置块）</summary>
        public bool SupportsAutoScan
        {
            get => _supportsAutoScan;
            internal set => this.RaiseAndSetIfChanged(ref _supportsAutoScan, value);
        }

        /// <summary>自动扫码（进入扫码状态时按间隔发送触发指令）</summary>
        public bool AutoScan
        {
            get => _autoScan;
            set => this.RaiseAndSetIfChanged(ref _autoScan, value);
        }

        /// <summary>自动扫码触发指令（字符串，经 ScanUtils.Send 发送）</summary>
        public string AutoScanCommand
        {
            get => _autoScanCommand;
            set => this.RaiseAndSetIfChanged(ref _autoScanCommand, value);
        }

        /// <summary>触发指令发送间隔毫秒</summary>
        public int ScanTriggerIntervalMs
        {
            get => _scanTriggerIntervalMs;
            set => this.RaiseAndSetIfChanged(ref _scanTriggerIntervalMs, value);
        }

        /// <summary>自动扫码触发超时毫秒（0 = 无超时限制）</summary>
        public int ScanTriggerTimeoutMs
        {
            get => _scanTriggerTimeoutMs;
            set => this.RaiseAndSetIfChanged(ref _scanTriggerTimeoutMs, value);
        }

        /// <summary>键盘仿真出码判定的相邻按键事件最大间隔毫秒（仅 USB 枪生效；调小可减少人工快打误判）</summary>
        public int WedgeBurstIntervalMs
        {
            get => _wedgeBurstIntervalMs;
            set => this.RaiseAndSetIfChanged(ref _wedgeBurstIntervalMs, value);
        }

        /// <summary>当前是否为 USB 键盘仿真枪（决定「出码判定间隔」设置块是否显示）</summary>
        public bool IsKeyboardWedge
            => string.Equals(TypeId, HardwareDeviceTypes.ScanUsb, StringComparison.Ordinal);

        /// <summary>取码方式（多工位共用扫码枪时的条码路由策略）</summary>
        public ScanCodeRoutingMode CodeRoutingMode
        {
            get => _codeRoutingMode;
            set => this.RaiseAndSetIfChanged(ref _codeRoutingMode, value);
        }

        /// <summary>插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> AvailableTypes => _host.ScanTypeOptions;

        /// <summary>取码方式下拉选项（枚举值 + 本地化显示名）</summary>
        public IReadOnlyList<CodeRoutingModeOption> AvailableCodeRoutingModes => _host.CodeRoutingModeOptions;

        /// <summary>连接参数动态表单（顺序即描述符声明顺序）</summary>
        public ObservableCollection<ConnectionPropertyEditorViewModel> SettingsEditors { get; } = [];

        /// <summary>自动扫码触发参数动态表单（描述符标记 AutoScanSection 的参数，渲染在自动扫码设置块内）</summary>
        public ObservableCollection<ConnectionPropertyEditorViewModel> AutoScanTriggerEditors { get; } = [];

        /// <summary>全部参数编辑器（主表单 + 自动扫码分组；按 Key 查找与全量回写用）</summary>
        private IEnumerable<ConnectionPropertyEditorViewModel> AllEditors
            => SettingsEditors.Concat(AutoScanTriggerEditors);

        /// <summary>按描述符重建参数编辑器（退订旧行、重建并订阅值变化，随后初算条件可见性）</summary>
        internal void RebuildEditors(IReadOnlyList<ConnectionPropertyDescriptor> properties)
        {
            foreach (ConnectionPropertyEditorViewModel editor in AllEditors)
            {
                editor.PropertyChanged -= OnEditorPropertyChanged;
            }

            SettingsEditors.Clear();
            AutoScanTriggerEditors.Clear();
            foreach (ConnectionPropertyDescriptor property in properties)
            {
                ConnectionPropertyEditorViewModel editor = new(property);
                editor.PropertyChanged += OnEditorPropertyChanged;
                (property.AutoScanSection ? AutoScanTriggerEditors : SettingsEditors).Add(editor);
            }

            RefreshConditionalVisibility();
        }

        /// <summary>参数值变化时重算条件可见性（依赖键当前值驱动；其他属性变化忽略）</summary>
        private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ConnectionPropertyEditorViewModel.Value))
            {
                RefreshConditionalVisibility();
            }
        }

        /// <summary>重算全部参数编辑器的条件可见性（依赖键当前值驱动；未声明条件者恒显示）</summary>
        internal void RefreshConditionalVisibility()
        {
            foreach (ConnectionPropertyEditorViewModel editor in AllEditors)
            {
                string? dependencyValue = editor.VisibleWhenKey is null
                    ? null
                    : AllEditors
                        .FirstOrDefault(e => string.Equals(e.Key, editor.VisibleWhenKey, StringComparison.OrdinalIgnoreCase))
                        ?.Value;
                editor.RefreshVisibility(dependencyValue);
            }
        }

        /// <summary>从配置字典回填编辑器值（缺失键回退描述符默认值；末尾显式重算条件可见，
        /// 不依赖赋值差量事件——同值赋值会被 RaiseAndSetIfChanged 吞掉）</summary>
        internal void LoadValues(Dictionary<string, string>? settings)
        {
            foreach (ConnectionPropertyEditorViewModel editor in AllEditors)
            {
                editor.Value = settings is not null && settings.TryGetValue(editor.Key, out string? value) && value is not null
                    ? value
                    : editor.DefaultValue;
            }

            RefreshConditionalVisibility();
        }

        /// <summary>导出为配置实例（Settings 字典全量回写）</summary>
        internal ScanInstanceConfig ToConfig()
        {
            ScanInstanceConfig config = new()
            {
                Name = Name,
                TypeId = TypeId,
                AutoStart = AutoStart,
                AutoReconnect = AutoReconnect,
                ReconnectIntervalSeconds = ReconnectIntervalSeconds,
                AutoScan = SupportsAutoScan && AutoScan,
                AutoScanCommand = SupportsAutoScan ? AutoScanCommand : string.Empty,
                ScanTriggerIntervalMs = ScanTriggerIntervalMs,
                ScanTriggerTimeoutMs = ScanTriggerTimeoutMs,
                WedgeBurstIntervalMs = WedgeBurstIntervalMs,
                CodeRoutingMode = CodeRoutingMode,
            };
            foreach (ConnectionPropertyEditorViewModel editor in AllEditors)
            {
                config.Settings[editor.Key] = editor.Value ?? string.Empty;
            }

            return config;
        }
    }
}
