
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Hardware.Abstractions;

namespace AppFramework.Hardware.Scan.Plugins
{
    /// <summary>
    /// 扫码枪插件配置读取帮助：按描述符声明读取实例配置字典
    /// （缺失/非法键回退描述符默认值）。
    /// </summary>
    public static class ScanConfigReader
    {
        /// <summary>读取字符串参数（缺失/空白回退默认值）</summary>
        /// <param name="properties">插件声明的连接参数元数据列表</param>
        /// <param name="config">扫码枪实例配置</param>
        /// <param name="key">参数键</param>
        public static string GetString(
            IReadOnlyList<ConnectionPropertyDescriptor> properties, ScanInstanceConfig config, string key)
        {
            ConnectionPropertyDescriptor descriptor = properties.First(p => p.Key == key);
            return config.Settings.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value)
                ? value
                : descriptor.DefaultValue;
        }

        /// <summary>读取整型参数（缺失/非法回退默认值）</summary>
        /// <param name="properties">插件声明的连接参数元数据列表</param>
        /// <param name="config">扫码枪实例配置</param>
        /// <param name="key">参数键</param>
        public static int GetInt(
            IReadOnlyList<ConnectionPropertyDescriptor> properties, ScanInstanceConfig config, string key)
        {
            ConnectionPropertyDescriptor descriptor = properties.First(p => p.Key == key);
            return config.Settings.TryGetValue(key, out string? value) && int.TryParse(value, out int parsed)
                ? parsed
                : int.Parse(descriptor.DefaultValue);
        }
    }
}
