using System.Collections.ObjectModel;
using System.ComponentModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using ReactiveUI;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 单个仪器实例配置行（硬件设置页仪器列表项）：
    /// 名称/类型/自启动/自动重连可编辑，连接参数按仪器插件描述符构建动态表单；
    /// 修改名称/类型时触发宿主联动（同步工位引用与可用仪器集合）。
    /// 连接参数支持条件可见（Com/Tcp 参数组按传输模式切换显隐）。
    /// </summary>
    public class InstrumentSettingItemViewModel : ViewModelBase, IHardwareConnectionSettingItem
    {
        private readonly HardwareSettingViewModel _host;
        private string _name = string.Empty;
        private string _typeId = string.Empty;
        private bool _autoStart = true;
        private bool _autoReconnect;
        private int _reconnectIntervalSeconds;

        public InstrumentSettingItemViewModel(HardwareSettingViewModel host, string typeId, string name)
        {
            _host = host;
            _typeId = typeId;
            _name = name;
        }

        /// <summary>仪器名称（全局唯一，注册到硬件注册表的唯一标识；修改时同步工位引用）</summary>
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
                _host.OnInstrumentNameChanged(oldName, value);
            }
        }

        /// <summary>插件类型标识（下拉选择；切换时重建参数编辑器并触发工位仪器联动）</summary>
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

                // 重建编辑器：同名键保留已填值，缺失键取新描述符默认值
                Dictionary<string, string> previousValues = SettingsEditors.ToDictionary(e => e.Key, e => e.Value);
                IInstrumentPluginDescriptor? descriptor = _host.ResolveInstrumentDescriptor(value);
                RebuildEditors(descriptor?.ConnectionProperties ?? []);
                foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
                {
                    if (previousValues.TryGetValue(editor.Key, out string? previous))
                    {
                        editor.Value = previous;
                    }
                }

                // 同值赋值不触发差量事件，末尾显式重算一次条件可见性
                RefreshConditionalVisibility();

                _host.OnInstrumentTypeChanged(this);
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
            => ConfigRangeResolver.FindAttribute(typeof(InstrumentInstanceConfig), nameof(InstrumentInstanceConfig.ReconnectIntervalSeconds))?.Minimum ?? double.MinValue;

        public double ReconnectIntervalMaximum
            => ConfigRangeResolver.FindAttribute(typeof(InstrumentInstanceConfig), nameof(InstrumentInstanceConfig.ReconnectIntervalSeconds))?.Maximum ?? double.MaxValue;

        /// <summary>插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> AvailableTypes => _host.InstrumentTypeOptions;

        /// <summary>连接参数动态表单（顺序即描述符声明顺序）</summary>
        public ObservableCollection<ConnectionPropertyEditorViewModel> SettingsEditors { get; } = [];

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

        /// <summary>从配置字典回填编辑器值（缺失键回退描述符默认值；末尾显式重算条件可见，
        /// 不依赖赋值差量事件——同值赋值会被 RaiseAndSetIfChanged 吞掉）</summary>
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

        /// <summary>导出为配置实例（Settings 字典全量回写）</summary>
        internal InstrumentInstanceConfig ToConfig()
        {
            InstrumentInstanceConfig config = new()
            {
                Name = Name,
                TypeId = TypeId,
                AutoStart = AutoStart,
                AutoReconnect = AutoReconnect,
                ReconnectIntervalSeconds = ReconnectIntervalSeconds,
            };
            foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
            {
                config.Settings[editor.Key] = editor.Value ?? string.Empty;
            }

            return config;
        }
    }
}
