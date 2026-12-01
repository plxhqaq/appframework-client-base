using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Plugins;
using ReactiveUI;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 单个 PLC 连接实例配置行（硬件设置页 PLC 列表项）：
    /// 名称/类型可编辑，连接参数按插件描述符构建动态表单；修改时触发宿主联动。
    /// </summary>
    public class PlcSettingItemViewModel : ViewModelBase, IHardwareConnectionSettingItem
    {
        private readonly HardwareSettingViewModel _host;
        private string _name = string.Empty;
        private string _typeId = string.Empty;
        private bool _autoStart = true;
        private bool _autoReconnect;
        private int _reconnectIntervalSeconds;

        public PlcSettingItemViewModel(HardwareSettingViewModel host, string typeId, string name)
        {
            _host = host;
            _typeId = typeId;
            _name = name;
        }

        /// <summary>PLC 连接名称（全局唯一，修改时同步工位引用）</summary>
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
                _host.OnPlcNameChanged(oldName, value);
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

                this.RaiseAndSetIfChanged(ref _typeId, value);

                Dictionary<string, string> previousValues = SettingsEditors.ToDictionary(e => e.Key, e => e.Value);
                IPlcPluginDescriptor? descriptor = _host.ResolvePlcDescriptor(value);
                SettingsEditors.Clear();
                if (descriptor is not null)
                {
                    RebuildEditors(descriptor.ConnectionProperties);
                    foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
                    {
                        if (previousValues.TryGetValue(editor.Key, out string? previous))
                        {
                            editor.Value = previous;
                        }
                    }
                }

                // 工位页的 PLC 下拉按实例类型过滤：类型变了必须重建，否则会停留在旧类型的过滤结果。
                // 典型：新增行默认 Modbus-TCP，改成 Modbus-RTU 后「只允许 Modbus-RTU」的模块
                // （如伺服压机）工位下拉永远为空，直到增删行或重开设置页。
                _host.OnPlcTypeChanged(this);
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
            => ConfigRangeResolver.FindAttribute(typeof(PlcConnectionConfig), nameof(PlcConnectionConfig.ReconnectIntervalSeconds))?.Minimum ?? double.MinValue;

        public double ReconnectIntervalMaximum
            => ConfigRangeResolver.FindAttribute(typeof(PlcConnectionConfig), nameof(PlcConnectionConfig.ReconnectIntervalSeconds))?.Maximum ?? double.MaxValue;

        /// <summary>插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> AvailableTypes => _host.PlcTypeOptions;

        /// <summary>连接参数动态表单（顺序即描述符声明顺序）</summary>
        public ObservableCollection<ConnectionPropertyEditorViewModel> SettingsEditors { get; } = [];

        /// <summary>按描述符重建参数编辑器（清空并取默认值）</summary>
        internal void RebuildEditors(IReadOnlyList<ConnectionPropertyDescriptor> properties)
        {
            SettingsEditors.Clear();
            foreach (ConnectionPropertyDescriptor property in properties)
            {
                SettingsEditors.Add(new ConnectionPropertyEditorViewModel(property));
            }
        }

        /// <summary>从配置字典回填编辑器值（缺失键回退描述符默认值）</summary>
        internal void LoadValues(Dictionary<string, string>? settings)
        {
            foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
            {
                editor.Value = settings is not null && settings.TryGetValue(editor.Key, out string? value) && value is not null
                    ? value
                    : editor.DefaultValue;
            }
        }

        /// <summary>导出为配置实例（Settings 字典全量回写）</summary>
        internal PlcConnectionConfig ToConfig()
        {
            PlcConnectionConfig config = new()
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
