using System.Collections.ObjectModel;
using System.ComponentModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Module;
using ReactiveUI;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 单个伺服压机实例配置行（硬件设置页「伺服压机」页签列表项）：
    /// 名称/类型可编辑，连接参数按插件描述符构建动态表单，设备参数面板由模块经
    /// <see cref="IHardwareParametersPanel"/> 提供（宿主不引用模块类型）。
    /// 与 PLC 行同构：改名/改型触发宿主联动（工位引用同步、下拉重建）。
    /// </summary>
    public class ServoPressSettingItemViewModel : ViewModelBase, IHardwareConnectionSettingItem
    {
        private readonly HardwareSettingViewModel _host;
        private string _name = string.Empty;
        private string _typeId = string.Empty;
        private bool _autoStart = true;
        private bool _autoReconnect = true;
        private int _reconnectIntervalSeconds;
        private string _parametersJson = string.Empty;
        private IHardwareParametersPanel? _parametersPanel;

        public ServoPressSettingItemViewModel(HardwareSettingViewModel host, string typeId, string name)
        {
            _host = host;
            _typeId = typeId;
            _name = name;
        }

        /// <summary>压机实例名称（全局唯一；改名时同步工位引用）</summary>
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
                _host.OnServoPressNameChanged(oldName, value);
            }
        }

        /// <summary>插件类型标识（下拉选择；切换时重建连接参数编辑器并按新类型重建参数面板）</summary>
        public string TypeId
        {
            get => _typeId;
            set
            {
                if (value == _typeId)
                {
                    return;
                }

                this.RaiseAndSetIfChanged(ref _typeId, value);

                Dictionary<string, string> previousValues = SettingsEditors.ToDictionary(e => e.Key, e => e.Value);
                IServoPressPluginDescriptor? descriptor = _host.ResolveServoPressDescriptor(value);
                RebuildEditors(descriptor?.ConnectionProperties ?? []);
                foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
                {
                    if (previousValues.TryGetValue(editor.Key, out string? previous))
                    {
                        editor.Value = previous;
                    }
                }

                RefreshConditionalVisibility();

                // 工位页的伺服压机下拉按实例类型过滤：类型变了必须重建，
                // 否则会停留在旧类型的过滤结果（与 PLC 行同一缺陷模式）。
                _host.OnServoPressTypeChanged(this);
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
            => ConfigRangeResolver.FindAttribute(typeof(ServoPressInstanceConfig), nameof(ServoPressInstanceConfig.ReconnectIntervalSeconds))?.Minimum ?? double.MinValue;

        public double ReconnectIntervalMaximum
            => ConfigRangeResolver.FindAttribute(typeof(ServoPressInstanceConfig), nameof(ServoPressInstanceConfig.ReconnectIntervalSeconds))?.Maximum ?? double.MaxValue;

        /// <summary>插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> AvailableTypes => _host.ServoPressTypeOptions;

        /// <summary>连接参数动态表单（顺序即描述符声明顺序）</summary>
        public ObservableCollection<ConnectionPropertyEditorViewModel> SettingsEditors { get; } = [];

        /// <summary>
        /// 模块参数面板（设备安装/调试参数，实现 <see cref="IHardwareParametersPanel"/>）：
        /// 由模块描述符创建，面板 ViewModel 由模块 UI 资源字典的隐式 DataTemplate 渲染。
        /// null = 该类型无模块参数（宿主不渲染参数区）。
        /// </summary>
        public IHardwareParametersPanel? ParametersPanel
        {
            get => _parametersPanel;
            internal set
            {
                this.RaiseAndSetIfChanged(ref _parametersPanel, value);
                this.RaisePropertyChanged(nameof(ShowsParametersPanel));
            }
        }

        /// <summary>是否显示参数区（面板存在才显示）</summary>
        public bool ShowsParametersPanel => _parametersPanel is not null;

        /// <summary>设备参数 JSON（模块编解码，宿主只搬运；供保存时原样落盘）</summary>
        internal string ParametersJson => _parametersPanel?.WriteTo() ?? _parametersJson;

        /// <summary>按描述符重建参数编辑器（退订旧行、重建并订阅值变化，随后初算条件可见性）</summary>
        internal void RebuildEditors(IReadOnlyList<ConnectionPropertyDescriptor> properties)
        {
            foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
            {
                editor.PropertyChanged -= OnEditorPropertyChanged;
            }

            SettingsEditors.Clear();
            foreach (ConnectionPropertyDescriptor property in properties)
            {
                ConnectionPropertyEditorViewModel editor = new(property);
                editor.PropertyChanged += OnEditorPropertyChanged;
                SettingsEditors.Add(editor);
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
            foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
            {
                string? dependencyValue = editor.VisibleWhenKey is null
                    ? null
                    : SettingsEditors
                        .FirstOrDefault(e => string.Equals(e.Key, editor.VisibleWhenKey, StringComparison.OrdinalIgnoreCase))
                        ?.Value;
                editor.RefreshVisibility(dependencyValue);
            }
        }

        /// <summary>从配置字典回填编辑器值（缺失键回退描述符默认值；末尾显式重算条件可见）</summary>
        internal void LoadValues(Dictionary<string, string>? settings)
        {
            foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
            {
                editor.Value = settings is not null && settings.TryGetValue(editor.Key, out string? value) && value is not null
                    ? value
                    : editor.DefaultValue;
            }

            RefreshConditionalVisibility();
        }

        /// <summary>导入配置里的参数 JSON 并建面板（宿主在加载/新建场景调用）</summary>
        internal void LoadParameters(string? parametersJson, Action changed)
        {
            _parametersJson = parametersJson ?? string.Empty;
            IHardwareParametersPanel? panel = _host.CreateServoPressParametersPanel(TypeId);
            if (panel is null)
            {
                ParametersPanel = null;
                return;
            }

            panel.Load(_parametersJson, changed);
            if (panel is IHardwareDeviceAwarePanel deviceAware)
            {
                deviceAware.BindDeviceResolver(() => _host.ResolveServoPressDevice(Name));
            }
            ParametersPanel = panel;
        }

        /// <summary>导出为配置实例（Settings 字典全量回写；参数 JSON 取模块面板最新序列化结果）</summary>
        internal ServoPressInstanceConfig ToConfig()
        {
            ServoPressInstanceConfig config = new()
            {
                Name = Name,
                TypeId = TypeId,
                AutoStart = AutoStart,
                AutoReconnect = AutoReconnect,
                ReconnectIntervalSeconds = ReconnectIntervalSeconds,
                ParametersJson = ParametersJson,
            };
            foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
            {
                config.Settings[editor.Key] = editor.Value ?? string.Empty;
            }

            return config;
        }
    }
}
