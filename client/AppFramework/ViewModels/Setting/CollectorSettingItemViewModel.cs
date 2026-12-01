using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 单个数据采集器实例配置行（硬件设置页采集器列表项）：
    /// 名称/类型可编辑，连接参数按插件描述符构建动态表单；修改时触发宿主联动。
    /// </summary>
    public class CollectorSettingItemViewModel : ViewModelBase, IHardwareConnectionSettingItem
    {
        private readonly HardwareSettingViewModel _host;
        private string _name = string.Empty;
        private string _typeId = string.Empty;
        private bool _autoStart = true;
        private bool _autoReconnect;
        private int _reconnectIntervalSeconds;
        private string _channelsSummary = string.Empty;

        public CollectorSettingItemViewModel(HardwareSettingViewModel host, string typeId, string name)
        {
            _host = host;
            _typeId = typeId;
            _name = name;
        }

        /// <summary>采集器名称（全局唯一，注册与数据源过滤键；修改时同步工位引用）</summary>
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
                _host.OnCollectorNameChanged(oldName, value);
            }
        }

        /// <summary>插件类型标识（下拉选择；切换时重建参数编辑器并触发工位通道联动）</summary>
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
                ICollectorPluginDescriptor? descriptor = _host.ResolveCollectorDescriptor(value);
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

                    // 重建每通道名称编辑行（保留同名通道已填自定义名）后刷新摘要
                    RebuildChannelNames(descriptor.Channels);
                    RefreshChannelsSummary(descriptor.Channels);
                }
                else
                {
                    ChannelNames.Clear();
                    ChannelsSummary = string.Empty;
                }

                _host.OnCollectorTypeChanged(this);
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
            => ConfigRangeResolver.FindAttribute(typeof(CollectorConfig), nameof(CollectorConfig.ReconnectIntervalSeconds))?.Minimum ?? double.MinValue;

        public double ReconnectIntervalMaximum
            => ConfigRangeResolver.FindAttribute(typeof(CollectorConfig), nameof(CollectorConfig.ReconnectIntervalSeconds))?.Maximum ?? double.MaxValue;

        /// <summary>插件类型下拉选项（TypeId + 本地化显示名）</summary>
        public IReadOnlyList<PluginTypeOption> AvailableTypes => _host.CollectorTypeOptions;

        /// <summary>连接参数动态表单（顺序即描述符声明顺序）</summary>
        public ObservableCollection<ConnectionPropertyEditorViewModel> SettingsEditors { get; } = [];

        /// <summary>插件声明的通道摘要（只读，如“编码器、称重”；始终显示原始名称，不随自定义名变化）</summary>
        public string ChannelsSummary
        {
            get => _channelsSummary;
            private set => this.RaiseAndSetIfChanged(ref _channelsSummary, value);
        }

        /// <summary>每通道显示名编辑行（通道 Id + 本地化默认名 + 自定义名输入）</summary>
        public ObservableCollection<ChannelNameItemViewModel> ChannelNames { get; } = [];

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

        /// <summary>加载每通道名称与显示单位编辑行（自定义名/单位取配置，空 = 使用描述符默认）</summary>
        internal void LoadChannelNames(
            IReadOnlyList<ChannelDescriptor> channels,
            Dictionary<string, string>? displayNames,
            Dictionary<string, string>? units)
        {
            ChannelNames.Clear();
            foreach (ChannelDescriptor channel in channels)
            {
                string custom = displayNames is not null && displayNames.TryGetValue(channel.Id, out string? value)
                    ? value ?? string.Empty
                    : string.Empty;
                string? unit = units is not null && units.TryGetValue(channel.Id, out string? unitValue)
                    ? unitValue
                    : null;
                ChannelNames.Add(new ChannelNameItemViewModel(
                    channel.Id, LanguageManager.Instance[channel.DisplayNameKey], custom, channel.DefaultUnit, unit));
            }
        }

        /// <summary>按描述符重建每通道编辑行（保留同 ChannelId 已填自定义名与单位）</summary>
        internal void RebuildChannelNames(IReadOnlyList<ChannelDescriptor> channels)
        {
            Dictionary<string, string> previousCustom = ChannelNames
                .Where(c => c.CustomName.Length > 0)
                .ToDictionary(c => c.ChannelId, c => c.CustomName, StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> previousUnits = ChannelNames
                .Where(c => c.UnitText.Length > 0)
                .ToDictionary(c => c.ChannelId, c => c.UnitText, StringComparer.OrdinalIgnoreCase);
            LoadChannelNames(channels, previousCustom, previousUnits);
        }

        /// <summary>收集本采集器各通道的非空显示单位覆盖（通道 Id → 单位文本；供宿主写入 ChannelDisplayUnitSettings）</summary>
        internal Dictionary<string, string> CollectUnits()
        {
            Dictionary<string, string> units = new(StringComparer.OrdinalIgnoreCase);
            foreach (ChannelNameItemViewModel channel in ChannelNames)
            {
                if (channel.UnitText.Trim().Length > 0)
                {
                    units[channel.ChannelId] = channel.UnitText.Trim();
                }
            }

            return units;
        }

        /// <summary>刷新通道摘要（始终显示描述符原始本地化名，不使用自定义名，避免误解）</summary>
        internal void RefreshChannelsSummary(IReadOnlyList<ChannelDescriptor> channels)
        {
            ChannelsSummary = string.Join("、", channels.Select(c => LanguageManager.Instance[c.DisplayNameKey]));
        }

        /// <summary>导出为配置实例（Settings 字典与自定义通道显示名全量回写）</summary>
        internal CollectorConfig ToConfig()
        {
            CollectorConfig config = new()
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

            foreach (ChannelNameItemViewModel channel in ChannelNames)
            {
                if (channel.CustomName.Length > 0)
                {
                    config.ChannelDisplayNames[channel.ChannelId] = channel.CustomName;
                }
            }

            return config;
        }
    }
}
