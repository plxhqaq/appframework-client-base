using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Android;

/// <summary>显式序列号 ADB Android 插件。</summary>
public sealed class AdbAndroidPlugin : IAndroidDevicePluginDescriptor
{
    private static readonly AdbConnectionOptions Defaults = new();

    private AdbAndroidPlugin() { }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.AdbAndroid;

    /// <inheritdoc />
    public string DisplayNameKey => "HSW_PluginAdbAndroid";

    /// <inheritdoc />
    public IReadOnlyList<ConnectionPropertyDescriptor> ConnectionProperties { get; } =
    [
        new() { Key = "SerialNumber", DisplayNameKey = "HSW_AdbSerialNumber", Kind = PropertyEditorKind.Text, DefaultValue = string.Empty },
        new() { Key = "AdbPath", DisplayNameKey = "HSW_AdbPath", Kind = PropertyEditorKind.Text, DefaultValue = Defaults.AdbPath },
        new() { Key = "CommandTimeoutMs", DisplayNameKey = "HSW_AdbCommandTimeout", Kind = PropertyEditorKind.Integer, DefaultValue = "5000", Min = 1 },
        new() { Key = "CommandWatchdogMs", DisplayNameKey = "HSW_AdbCommandWatchdog", Kind = PropertyEditorKind.Integer, DefaultValue = "60000", Min = 1 },
        new() { Key = "DefaultIntervalMs", DisplayNameKey = "HSW_AdbDefaultInterval", Kind = PropertyEditorKind.Integer, DefaultValue = "800", Min = 0 }
    ];

    /// <summary>插件单例。</summary>
    public static AdbAndroidPlugin Instance { get; } = new();

    /// <inheritdoc />
    public IAndroidDevice CreateAndroidDevice(IServiceProvider services, AndroidDeviceInstanceConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);
        AdbConnectionOptions options = new()
        {
            SerialNumber = AndroidConfigReader.GetString(ConnectionProperties, config, "SerialNumber"),
            AdbPath = AndroidConfigReader.GetString(ConnectionProperties, config, "AdbPath"),
            CommandTimeoutMs = AndroidConfigReader.GetInt(ConnectionProperties, config, "CommandTimeoutMs"),
            CommandWatchdogMs = AndroidConfigReader.GetInt(ConnectionProperties, config, "CommandWatchdogMs"),
            DefaultIntervalMs = AndroidConfigReader.GetInt(ConnectionProperties, config, "DefaultIntervalMs")
        };

        AdbAndroidDevice device = new(config.Name, options)
        {
            AutoStart = config.AutoStart,
            AutoReconnect = config.AutoReconnect,
            ReconnectIntervalSeconds = config.ReconnectIntervalSeconds
        };
        device.SetConfigurationSnapshot(HardwareConfigSnapshotBuilder.Build(ConnectionProperties, config.Settings));
        return device;
    }
}
