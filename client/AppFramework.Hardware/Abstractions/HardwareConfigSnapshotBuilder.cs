namespace AppFramework.Hardware.Abstractions
{
    /// <summary>
    /// 硬件配置快照构建器：按插件描述符声明的连接参数元数据，将实例配置字典
    /// 转换为设备主页展示用的只读键值列表（缺失键回退描述符默认值，标签本地化）。
    /// 供各硬件插件工厂在创建设备实例后统一填充配置快照。
    /// </summary>
    public static class HardwareConfigSnapshotBuilder
    {
        /// <summary>
        /// 本地化委托（由组合根在启动时注入，默认恒等返回 key）。
        /// 示例：HardwareConfigSnapshotBuilder.Localizer = key => LanguageManager.Instance[key];
        /// </summary>
        public static Func<string, string> Localizer { get; set; } = static k => k;

        /// <summary>
        /// 构建配置快照。
        /// </summary>
        /// <param name="properties">插件声明的连接参数元数据列表</param>
        /// <param name="settings">实例配置字典（可为空，缺失键回退默认值）</param>
        /// <returns>已本地化的只读配置项列表</returns>
        public static IReadOnlyList<HardwareConfigItem> Build(
            IEnumerable<ConnectionPropertyDescriptor> properties,
            IReadOnlyDictionary<string, string>? settings)
        {
            ArgumentNullException.ThrowIfNull(properties);

            var descriptors = properties.ToList();
            var defaults = descriptors
                .GroupBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First().DefaultValue, StringComparer.OrdinalIgnoreCase);

            string EffectiveValue(string key)
            {
                if (settings is not null
                    && settings.TryGetValue(key, out string? configured)
                    && !string.IsNullOrWhiteSpace(configured))
                {
                    return configured;
                }

                return defaults.TryGetValue(key, out string? fallback) ? fallback : string.Empty;
            }

            var items = new List<HardwareConfigItem>();
            foreach (ConnectionPropertyDescriptor property in descriptors)
            {
                if (property.VisibleWhenKey is not null)
                {
                    string dependencyValue = EffectiveValue(property.VisibleWhenKey);
                    if (string.IsNullOrWhiteSpace(dependencyValue)
                        || property.VisibleWhenValues is null
                        || !property.VisibleWhenValues.Contains(dependencyValue))
                    {
                        continue;
                    }
                }

                items.Add(new HardwareConfigItem
                {
                    Label = Localizer(property.DisplayNameKey),
                    Value = EffectiveValue(property.Key),
                });
            }

            return items;
        }
    }
}
