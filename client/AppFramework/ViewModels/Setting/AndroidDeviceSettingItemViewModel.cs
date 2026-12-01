using System.Collections.ObjectModel;
using System.ComponentModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.Abstractions;
using ReactiveUI;

namespace AppFramework.ViewModels.Setting
{
    public class AndroidDeviceSettingItemViewModel : ViewModelBase, IHardwareConnectionSettingItem
    {
        private readonly HardwareSettingViewModel _host;
        private string _name = string.Empty;
        private string _typeId = string.Empty;
        private bool _autoStart = true;
        private bool _autoReconnect = true;
        private int _reconnectIntervalSeconds = 5;

        public AndroidDeviceSettingItemViewModel(HardwareSettingViewModel host, string typeId, string name)
        {
            _host = host;
            _typeId = typeId;
            _name = name;
        }

        public string Name
        {
            get => _name;
            set
            {
                if (value == _name) return;
                string oldName = _name;
                this.RaiseAndSetIfChanged(ref _name, value);
                _host.OnAndroidDeviceNameChanged(oldName, value);
            }
        }

        public string TypeId
        {
            get => _typeId;
            set
            {
                if (value == _typeId) return;
                this.RaiseAndSetIfChanged(ref _typeId, value);
                Dictionary<string, string> previousValues = SettingsEditors.ToDictionary(e => e.Key, e => e.Value);
                IAndroidDevicePluginDescriptor? descriptor = _host.ResolveAndroidDeviceDescriptor(value);
                RebuildEditors(descriptor?.ConnectionProperties ?? []);
                foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
                {
                    if (previousValues.TryGetValue(editor.Key, out string? previous))
                    {
                        editor.Value = previous;
                    }
                }
                _host.OnAndroidDeviceTypeChanged(this);
            }
        }

        public bool AutoStart
        {
            get => _autoStart;
            set => this.RaiseAndSetIfChanged(ref _autoStart, value);
        }

        public bool AutoReconnect
        {
            get => _autoReconnect;
            set => this.RaiseAndSetIfChanged(ref _autoReconnect, value);
        }

        public int ReconnectIntervalSeconds
        {
            get => _reconnectIntervalSeconds;
            set => this.RaiseAndSetIfChanged(ref _reconnectIntervalSeconds, value);
        }

        public double ReconnectIntervalMinimum
            => ConfigRangeResolver.FindAttribute(typeof(AndroidDeviceInstanceConfig), nameof(AndroidDeviceInstanceConfig.ReconnectIntervalSeconds))?.Minimum ?? double.MinValue;

        public double ReconnectIntervalMaximum
            => ConfigRangeResolver.FindAttribute(typeof(AndroidDeviceInstanceConfig), nameof(AndroidDeviceInstanceConfig.ReconnectIntervalSeconds))?.Maximum ?? double.MaxValue;

        public IReadOnlyList<PluginTypeOption> AvailableTypes => _host.AndroidDeviceTypeOptions;
        public ObservableCollection<ConnectionPropertyEditorViewModel> SettingsEditors { get; } = [];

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
        }

        private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ConnectionPropertyEditorViewModel.Value))
            {
                foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
                {
                    string? dependencyValue = editor.VisibleWhenKey is null
                        ? null
                        : SettingsEditors.FirstOrDefault(x => string.Equals(x.Key, editor.VisibleWhenKey, StringComparison.OrdinalIgnoreCase))?.Value;
                    editor.RefreshVisibility(dependencyValue);
                }
            }
        }

        internal void LoadValues(Dictionary<string, string>? settings)
        {
            foreach (ConnectionPropertyEditorViewModel editor in SettingsEditors)
            {
                editor.Value = settings is not null && settings.TryGetValue(editor.Key, out string? value) && value is not null
                    ? value
                    : editor.DefaultValue;
            }
        }

        internal AndroidDeviceInstanceConfig ToConfig()
        {
            AndroidDeviceInstanceConfig config = new()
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
