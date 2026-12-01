using System.Collections.ObjectModel;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Android;
using AppFramework.UI.Notifications;

namespace AppFramework.ViewModels.Setting
{
    public class AndroidDeviceSectionViewModel : ViewModelBase
    {
        private readonly HardwareSettingViewModel _parent;
        private readonly IReadOnlyList<IAndroidDevicePluginDescriptor> _plugins;

        public AndroidDeviceSectionViewModel(HardwareSettingViewModel parent, IReadOnlyList<IAndroidDevicePluginDescriptor> plugins)
        {
            _parent = parent;
            _plugins = plugins;
            TypeOptions = plugins.Select(x => new PluginTypeOption(x.TypeId, x.DisplayNameKey)).ToList();
        }

        public ObservableCollection<AndroidDeviceSettingItemViewModel> Items { get; } = [];
        public IReadOnlyList<PluginTypeOption> TypeOptions { get; }

        public void Add()
        {
            IAndroidDevicePluginDescriptor? descriptor = _plugins.FirstOrDefault();
            if (descriptor is null)
            {
                AppMessage.Warning(LanguageManager.Instance["HSW_ValidationAndroidPluginMissing"]);
                return;
            }
            Items.Add(_parent.CreateAndroidDeviceItem(new AndroidDeviceInstanceConfig
            {
                Name = HardwareSettingViewModel.GenerateUniqueName(
                    HardwareSettingViewModel.GetDefaultNamePrefix("HSW_AndroidDefaultNamePrefix", "Android"),
                    Items.Select(x => x.Name)),
                TypeId = descriptor.TypeId,
            }));
            _parent.RefreshAllStationDeviceOptions();
        }

        public void Remove(AndroidDeviceSettingItemViewModel? device)
        {
            if (device is null) return;
            Items.Remove(device);
            _parent.RefreshAllStationDeviceOptions();
            _parent.FallBackStationsAndroidDevice(device.Name);
        }

        public void Load(List<AndroidDeviceInstanceConfig>? configs)
        {
            Items.Clear();
            foreach (AndroidDeviceInstanceConfig config in configs ?? [])
            {
                Items.Add(_parent.CreateAndroidDeviceItem(config));
            }
        }

        public List<AndroidDeviceInstanceConfig> ToConfigs() => Items.Select(x => x.ToConfig()).ToList();
    }
}
