using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Instrument;

/// <summary>
/// 仪器插件配置读取帮助：按描述符声明读取实例配置字典
/// （缺失/非法键回退描述符默认值）。与 ScanConfigReader 同例。
/// </summary>
public static class InstrumentConfigReader
{
    /// <summary>读取字符串参数（缺失/空白回退默认值）</summary>
    /// <param name="properties">插件声明的连接参数元数据列表</param>
    /// <param name="config">仪器实例配置</param>
    /// <param name="key">参数键</param>
    public static string GetString(
        IReadOnlyList<ConnectionPropertyDescriptor> properties, InstrumentInstanceConfig config, string key)
    {
        ConnectionPropertyDescriptor descriptor = properties.First(p => p.Key == key);
        return config.Settings.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : descriptor.DefaultValue;
    }

    /// <summary>读取整型参数（缺失/非法回退默认值）</summary>
    /// <param name="properties">插件声明的连接参数元数据列表</param>
    /// <param name="config">仪器实例配置</param>
    /// <param name="key">参数键</param>
    public static int GetInt(
        IReadOnlyList<ConnectionPropertyDescriptor> properties, InstrumentInstanceConfig config, string key)
    {
        ConnectionPropertyDescriptor descriptor = properties.First(p => p.Key == key);
        return config.Settings.TryGetValue(key, out string? value) && int.TryParse(value, out int parsed)
            ? parsed
            : int.Parse(descriptor.DefaultValue);
    }

    /// <summary>读取布尔参数（缺失/非法回退默认值；兼容 1/0/true/false/on/off）</summary>
    /// <param name="properties">插件声明的连接参数元数据列表</param>
    /// <param name="config">仪器实例配置</param>
    /// <param name="key">参数键</param>
    public static bool GetBool(
        IReadOnlyList<ConnectionPropertyDescriptor> properties, InstrumentInstanceConfig config, string key)
    {
        ConnectionPropertyDescriptor descriptor = properties.First(p => p.Key == key);
        string value = config.Settings.TryGetValue(key, out string? raw) && !string.IsNullOrWhiteSpace(raw)
            ? raw
            : descriptor.DefaultValue;
        return value.Trim().ToLowerInvariant() switch
        {
            "1" or "true" or "on" or "yes" => true,
            "0" or "false" or "off" or "no" => false,
            _ => bool.TryParse(value, out bool parsed) && parsed
        };
    }
}
