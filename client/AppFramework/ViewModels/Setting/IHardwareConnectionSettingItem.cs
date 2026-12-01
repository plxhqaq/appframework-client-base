namespace AppFramework.ViewModels.Setting
{
    internal interface IHardwareConnectionSettingItem
    {
        bool AutoStart { get; }
        bool AutoReconnect { get; }
        int ReconnectIntervalSeconds { get; }
        double ReconnectIntervalMinimum { get; }
        double ReconnectIntervalMaximum { get; }
    }
}
