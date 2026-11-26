using AppFramework.Core.Config.Interface;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 软件清零值配置。两级字典：工位名 → 通道 Id → 软件清零值
    /// （换算公式：物理值 = 原始值 × 系数 + 清零值），独立保存为 SoftwareZeroSettings.json。
    /// 由设备调试页写入（硬件清零不支持时框架回退软件清零也写入此配置），
    /// 编排层读取后派生运行时通道换算表。
    /// </summary>
    [ConfigFile("SoftwareZeroSettings")]
    public class SoftwareZeroSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>清零值（工位名 → 通道 Id → 清零值；读写键忽略大小写）</summary>
        public Dictionary<string, Dictionary<string, double>> Values { get; set; } = new();

        /// <summary>读取指定工位通道的清零值（未配置返回 0.0）</summary>
        public double GetValue(string stationName, string channelId)
            => TryGetValue(stationName, channelId, out double value) ? value : 0.0;

        /// <summary>尝试读取指定工位通道的清零值（键忽略大小写）</summary>
        public bool TryGetValue(string stationName, string channelId, out double value)
        {
            value = 0.0;
            Dictionary<string, double>? channels = FindChannels(stationName);
            if (channels is null)
            {
                return false;
            }

            foreach (KeyValuePair<string, double> pair in channels)
            {
                if (string.Equals(pair.Key, channelId, StringComparison.OrdinalIgnoreCase))
                {
                    value = pair.Value;
                    return true;
                }
            }

            return false;
        }

        /// <summary>写入指定工位通道的清零值（键忽略大小写，已存在的键名复用）</summary>
        public void SetValue(string stationName, string channelId, double value)
        {
            if (string.IsNullOrWhiteSpace(stationName) || string.IsNullOrWhiteSpace(channelId))
            {
                return;
            }

            Dictionary<string, double>? channels = FindChannels(stationName);
            if (channels is null)
            {
                channels = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                Values[stationName] = channels;
            }

            string key = channelId;
            foreach (string existingKey in channels.Keys)
            {
                if (string.Equals(existingKey, channelId, StringComparison.OrdinalIgnoreCase))
                {
                    key = existingKey;
                    break;
                }
            }

            channels[key] = value;
        }

        /// <inheritdoc />
        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);

        private Dictionary<string, double>? FindChannels(string stationName)
        {
            if (string.IsNullOrWhiteSpace(stationName))
            {
                return null;
            }

            foreach (KeyValuePair<string, Dictionary<string, double>> pair in Values)
            {
                if (string.Equals(pair.Key, stationName, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value;
                }
            }

            return null;
        }
    }
}
