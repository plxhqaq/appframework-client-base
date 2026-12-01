using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    [ConfigFile("AndroidDeviceSettings")]
    public class AndroidDeviceSettings : IConfigItem
    {
        public int Version { get; set; } = 1;
        public List<AndroidDeviceInstanceConfig> AndroidDevices { get; set; } = [];

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
    }

    public class AndroidDeviceInstanceConfig
    {
        public string Name { get; set; } = "Android-1";
        public string TypeId { get; set; } = HardwareDeviceTypes.AdbAndroid;
        public bool AutoStart { get; set; } = true;
        public bool AutoReconnect { get; set; } = true;

        [ConfigRange(0, 600, DecimalPlaces = 0, Increment = 1)]
        public int ReconnectIntervalSeconds { get; set; } = 5;

        public Dictionary<string, string> Settings { get; set; } = new();
    }
}
