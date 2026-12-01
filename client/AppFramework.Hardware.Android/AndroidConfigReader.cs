using System.Globalization;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Android;

/// <summary>Android 插件配置读取：缺失或不可解析值回退描述符默认值。</summary>
internal static class AndroidConfigReader
{
    internal static string GetString(
        IReadOnlyList<ConnectionPropertyDescriptor> properties,
        AndroidDeviceInstanceConfig config,
        string key)
    {
        ConnectionPropertyDescriptor descriptor = GetDescriptor(properties, key);
        return config.Settings.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : descriptor.DefaultValue;
    }

    internal static int GetInt(
        IReadOnlyList<ConnectionPropertyDescriptor> properties,
        AndroidDeviceInstanceConfig config,
        string key)
    {
        ConnectionPropertyDescriptor descriptor = GetDescriptor(properties, key);
        return config.Settings.TryGetValue(key, out string? value)
            && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed)
            ? parsed
            : int.Parse(descriptor.DefaultValue, CultureInfo.InvariantCulture);
    }

    private static ConnectionPropertyDescriptor GetDescriptor(
        IReadOnlyList<ConnectionPropertyDescriptor> properties,
        string key)
    {
        return properties.First(property => property.Key == key);
    }
}
