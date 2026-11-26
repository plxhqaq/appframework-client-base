using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 通道显示单位配置。两级字典：采集器实例名 → 通道 Id → 单位文本（自由文本，仅影响呈现，
    /// 数值仍由 <see cref="ChannelCoefficientSettings"/> 换算系数决定），独立保存为 ChannelDisplayUnitSettings.json。
    /// 由硬件设置页「采集器设置」按采集器实例逐通道写入（单位跟硬件实际走、不随工位变化）；
    /// 消费端按 工位→其采集器→通道 读取以替换资源里写死的单位。未配置时运行时回退插件声明的默认单位，
    /// 故本配置不落默认值到盘（仅存用户显式覆盖）。
    /// </summary>
    [ConfigFile("ChannelDisplayUnitSettings")]
    public class ChannelDisplayUnitSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>显示单位（采集器实例名 → 通道 Id → 单位文本；读写键忽略大小写）</summary>
        public Dictionary<string, Dictionary<string, string>> Values { get; set; } = new();

        /// <summary>读取指定采集器通道已配置的单位文本（未配置返回 null，由调用方回退默认单位）</summary>
        public string? GetValue(string collectorName, string channelId)
            => TryGetValue(collectorName, channelId, out string? value) ? value : null;

        /// <summary>尝试读取指定采集器通道的单位文本（键忽略大小写）</summary>
        public bool TryGetValue(string collectorName, string channelId, out string? value)
        {
            value = null;
            Dictionary<string, string>? channels = FindChannels(collectorName);
            if (channels is null)
            {
                return false;
            }

            foreach (KeyValuePair<string, string> pair in channels)
            {
                if (string.Equals(pair.Key, channelId, StringComparison.OrdinalIgnoreCase))
                {
                    value = pair.Value;
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 写入指定采集器通道的单位文本（键忽略大小写，已存在的键名复用）。
        /// 传入空/空白视为清除该通道覆盖，移除键以保持"未配置=回退默认"的语义。
        /// </summary>
        public void SetValue(string collectorName, string channelId, string? value)
        {
            if (string.IsNullOrWhiteSpace(collectorName) || string.IsNullOrWhiteSpace(channelId))
            {
                return;
            }

            Dictionary<string, string>? channels = FindChannels(collectorName);
            if (channels is null)
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    return; // 无既有覆盖且写入空值：无需建表
                }

                channels = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                Values[collectorName] = channels;
            }

            // 复用已存在的等价键名（保持大小写一致），否则以传入通道 Id 为键
            string key = channelId;
            foreach (string existingKey in channels.Keys)
            {
                if (string.Equals(existingKey, channelId, StringComparison.OrdinalIgnoreCase))
                {
                    key = existingKey;
                    break;
                }
            }

            if (string.IsNullOrWhiteSpace(value))
            {
                channels.Remove(key);
                if (channels.Count == 0)
                {
                    // 采集器下无剩余覆盖：移除空表，避免落盘噪声
                    foreach (KeyValuePair<string, Dictionary<string, string>> pair in Values)
                    {
                        if (string.Equals(pair.Key, collectorName, StringComparison.OrdinalIgnoreCase))
                        {
                            Values.Remove(pair.Key);
                            break;
                        }
                    }
                }
                return;
            }

            channels[key] = value;
        }

        /// <inheritdoc />
        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);

        /// <summary>清空全部单位覆盖（硬件设置页保存时先清后按当前采集器全量回写，避免改名/删实例留残键）</summary>
        public void ClearAll() => Values.Clear();

        private Dictionary<string, string>? FindChannels(string collectorName)
        {
            if (string.IsNullOrWhiteSpace(collectorName))
            {
                return null;
            }

            foreach (KeyValuePair<string, Dictionary<string, string>> pair in Values)
            {
                if (string.Equals(pair.Key, collectorName, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }

            return null;
        }
    }
}
