using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Android.Tests;

public sealed class AdbAndroidPluginTests
{
    [Fact]
    public void Metadata_ExposesAndroidType_DisplayKey_AndAllConnectionProperties()
    {
        IAndroidDevicePluginDescriptor plugin = AdbAndroidPlugin.Instance;

        Assert.Equal(HardwareDeviceTypes.AdbAndroid, plugin.TypeId);
        Assert.Equal("AdbAndroid", plugin.TypeId);
        Assert.Equal("HSW_PluginAdbAndroid", plugin.DisplayNameKey);
        Assert.Equal(
            ["SerialNumber", "AdbPath", "CommandTimeoutMs", "DefaultIntervalMs",
                "ReadIntervalMs", "WriteIntervalMs", "SpecialIntervalMs"],
            plugin.ConnectionProperties.Select(static property => property.Key));
        Assert.Equal(PropertyEditorKind.Text, plugin.ConnectionProperties[0].Kind);
        Assert.Equal(PropertyEditorKind.Text, plugin.ConnectionProperties[1].Kind);
        Assert.All(plugin.ConnectionProperties.Skip(2), static property => Assert.Equal(PropertyEditorKind.Integer, property.Kind));
        Assert.Equal("5000", plugin.ConnectionProperties[2].DefaultValue);
        Assert.Equal("800", plugin.ConnectionProperties[3].DefaultValue);
        Assert.Equal("500", plugin.ConnectionProperties[4].DefaultValue);
        Assert.Equal("800", plugin.ConnectionProperties[5].DefaultValue);
        Assert.Equal("1000", plugin.ConnectionProperties[6].DefaultValue);
        Assert.Equal(1, plugin.ConnectionProperties[2].Min);
        Assert.All(plugin.ConnectionProperties.Skip(3), static property => Assert.Equal(0, property.Min));
    }

    [Fact]
    public void CreateAndroidDevice_ReadsSettings_SetsLifecycleFlags_AndBuildsSnapshot()
    {
        AndroidDeviceInstanceConfig config = new()
        {
            Name = "TR155-board",
            AutoStart = false,
            AutoReconnect = true,
            ReconnectIntervalSeconds = 17,
            Settings = new Dictionary<string, string>
            {
                ["SerialNumber"] = "SERIAL-1",
                ["AdbPath"] = "custom-adb",
                ["CommandTimeoutMs"] = "9000",
                ["DefaultIntervalMs"] = "1200",
                ["ReadIntervalMs"] = "0",
                ["WriteIntervalMs"] = "700",
                ["SpecialIntervalMs"] = "1500"
            }
        };

        using AdbAndroidDevice device = Assert.IsType<AdbAndroidDevice>(
            AdbAndroidPlugin.Instance.CreateAndroidDevice(new EmptyServiceProvider(), config));

        Assert.Equal(config.Name, device.Name);
        Assert.Equal("SERIAL-1", device.SerialNumber);
        Assert.Equal(HardwareCategory.AndroidDevice, device.Category);
        Assert.False(device.AutoStart);
        Assert.True(device.AutoReconnect);
        Assert.Equal(17, device.ReconnectIntervalSeconds);
        Assert.Equal(
            ["SERIAL-1", "custom-adb", "9000", "1200", "0", "700", "1500"],
            device.ConfigurationSnapshot.Select(static item => item.Value));
    }

    [Fact]
    public void CreateAndroidDevice_MissingSettingsUseDescriptorDefaults_ButStillRequireSerial()
    {
        AndroidDeviceInstanceConfig missingSerial = new() { Settings = [] };
        Assert.ThrowsAny<ArgumentException>(() =>
            AdbAndroidPlugin.Instance.CreateAndroidDevice(new EmptyServiceProvider(), missingSerial));

        AndroidDeviceInstanceConfig config = new() { Settings = { ["SerialNumber"] = "SERIAL-2" } };
        using IAndroidDevice device = AdbAndroidPlugin.Instance.CreateAndroidDevice(new EmptyServiceProvider(), config);
        Assert.Equal(
            ["SERIAL-2", new AdbConnectionOptions().AdbPath, "5000", "800", "500", "800", "1000"],
            device.ConfigurationSnapshot.Select(static item => item.Value));
    }

    private sealed class EmptyServiceProvider : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
