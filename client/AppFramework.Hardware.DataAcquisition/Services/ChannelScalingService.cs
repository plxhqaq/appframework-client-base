// ============================================================================
//  文件：ChannelScalingService.cs
//  说明：通道换算表服务实现。以「采集器 → 通道 → 换算参数」不可变快照表
//        存于 volatile 引用；ReplaceAll 重建整表后原子交换，读取路径无锁。
// ============================================================================

using AppFramework.Hardware.DataAcquisition.Abstractions;

namespace AppFramework.Hardware.DataAcquisition.Services
{
    /// <inheritdoc />
    public sealed class ChannelScalingService : IChannelScalingService
    {
        private static readonly ChannelScaling Identity = new(1.0, 0.0);

        private volatile Dictionary<string, Dictionary<string, ChannelScaling>> _table =
            new(StringComparer.OrdinalIgnoreCase);

        /// <inheritdoc />
        public ChannelScaling Get(string collectorName, string channelId)
        {
            if (string.IsNullOrWhiteSpace(collectorName) || string.IsNullOrWhiteSpace(channelId))
            {
                return Identity;
            }

            Dictionary<string, Dictionary<string, ChannelScaling>> table = _table;
            return table.TryGetValue(collectorName, out Dictionary<string, ChannelScaling>? channels) &&
                   channels.TryGetValue(channelId, out ChannelScaling scaling)
                ? scaling
                : Identity;
        }

        /// <inheritdoc />
        public void ReplaceAll(IEnumerable<ChannelScalingEntry> entries)
        {
            ArgumentNullException.ThrowIfNull(entries);

            Dictionary<string, Dictionary<string, ChannelScaling>> table =
                new(StringComparer.OrdinalIgnoreCase);
            foreach (ChannelScalingEntry entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry.CollectorName) || string.IsNullOrWhiteSpace(entry.ChannelId))
                {
                    continue;
                }

                if (!table.TryGetValue(entry.CollectorName, out Dictionary<string, ChannelScaling>? channels))
                {
                    channels = new Dictionary<string, ChannelScaling>(StringComparer.OrdinalIgnoreCase);
                    table[entry.CollectorName] = channels;
                }

                // 同一「采集器+通道」重复条目：后写覆盖
                channels[entry.ChannelId] = new ChannelScaling(entry.Scale, entry.Zero);
            }

            _table = table;
        }
    }
}
