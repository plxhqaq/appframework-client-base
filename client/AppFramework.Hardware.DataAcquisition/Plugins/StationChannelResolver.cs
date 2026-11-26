// ============================================================================
//  文件：StationChannelResolver.cs
//  说明：工位选定通道的统一解析（设置页勾选、配置规范化、图表轴单位共用一处）。
//        约定：StationHardwareConfig.Channels 第 1 个为 X 主轴、第 2 个为 Y 力值。
//        C2A4 描述符把 4 路模拟量排在 2 路编码器之前，若直接按勾选/描述符顺序落配置，
//        扭力/虚位工位就会出现「扭矩进 X、角度进 Y」以及轴单位互换，
//        故按通道物理量类别（编码器 → X、模拟量 → Y）统一排序后再落地。
// ============================================================================

namespace AppFramework.Hardware.DataAcquisition.Plugins
{
    /// <summary>
    /// 工位通道解析器：规范通道 Id、去重、不足 2 个时按角色补足，并按物理量类别排序。
    /// </summary>
    public static class StationChannelResolver
    {
        /// <summary>
        /// 按采集器插件描述符解析工位通道列表。
        /// </summary>
        /// <param name="selected">配置的通道 Id（可为空/含无效项，按描述符规范化）</param>
        /// <param name="descriptor">采集器插件描述符</param>
        public static List<string> Resolve(IReadOnlyList<string>? selected, ICollectorPluginDescriptor descriptor)
        {
            ArgumentNullException.ThrowIfNull(descriptor);
            return Resolve(selected, descriptor.Channels);
        }

        /// <summary>
        /// 解析工位通道列表：逐个规范 Id 化（忽略大小写）并去重；不足 2 个时先补缺失角色
        /// （已有模拟量补编码器、已有编码器补模拟量），再按描述符顺序补足；
        /// 结果同时含编码器与模拟量时稳定重排为「编码器在前（X 主轴）、模拟量在后（Y 力值）」。
        /// 未声明物理量类别（<see cref="ChannelQuantity.Unknown"/>）的通道不参与重排，保持既有顺序。
        /// </summary>
        /// <param name="selected">配置的通道 Id（可为空/含无效项）</param>
        /// <param name="channels">描述符声明的通道列表</param>
        public static List<string> Resolve(IReadOnlyList<string>? selected, IReadOnlyList<ChannelDescriptor> channels)
        {
            ArgumentNullException.ThrowIfNull(channels);

            List<string> result = [];
            if (selected is not null)
            {
                foreach (string channelId in selected)
                {
                    ChannelDescriptor? match = channels.FirstOrDefault(c =>
                        string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase));
                    if (match is not null && !result.Contains(match.Id, StringComparer.OrdinalIgnoreCase))
                    {
                        result.Add(match.Id);
                    }
                }
            }

            // 不足 2 个按角色补足：缺编码器（X 主轴）先补编码器，缺模拟量（Y 力值）再补模拟量；
            // 描述符未声明类别时两步都不命中，落到下面的描述符顺序补足（保持旧行为）
            if (result.Count < 2)
            {
                AddFirstMissing(result, channels, ChannelQuantity.Encoder);
            }
            if (result.Count < 2)
            {
                AddFirstMissing(result, channels, ChannelQuantity.Analog);
            }

            // 其余仍不足按描述符顺序补足（跳过已选）
            foreach (ChannelDescriptor channel in channels)
            {
                if (result.Count >= 2)
                {
                    break;
                }
                if (!result.Contains(channel.Id, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(channel.Id);
                }
            }

            return SortByRole(result, channels);
        }

        /// <summary>
        /// 仅按角色排序（不规范化/不去重/不补足）：供设置页勾选联动使用，
        /// 保持「选定列表与勾选项一致」的同时把编码器排到模拟量之前。
        /// 仅当列表同时含编码器与模拟量时重排，其余情况保持原序。
        /// </summary>
        /// <param name="channelIds">已选通道 Id（按界面顺序）</param>
        /// <param name="channels">描述符声明的通道列表</param>
        public static List<string> SortByQuantity(IEnumerable<string> channelIds, IReadOnlyList<ChannelDescriptor> channels)
        {
            ArgumentNullException.ThrowIfNull(channelIds);
            ArgumentNullException.ThrowIfNull(channels);
            return SortByRole([.. channelIds], channels);
        }

        /// <summary>补入描述符中首个该类别且未选中的通道（已选到 2 个或描述符无该类别时不动作）</summary>
        private static void AddFirstMissing(
            List<string> result, IReadOnlyList<ChannelDescriptor> channels, ChannelQuantity quantity)
        {
            if (result.Count >= 2 || result.Any(id => QuantityOf(id, channels) == quantity))
            {
                return;
            }

            ChannelDescriptor? candidate = channels.FirstOrDefault(c =>
                c.Quantity == quantity && !result.Contains(c.Id, StringComparer.OrdinalIgnoreCase));
            if (candidate is not null)
            {
                result.Add(candidate.Id);
            }
        }

        /// <summary>
        /// 稳定重排：编码器 → 模拟量 → 未声明。仅当列表同时含编码器与模拟量时重排，
        /// 其余情况（单一类别/均未声明）保持既有顺序，不影响历史配置与未声明类别的插件。
        /// </summary>
        private static List<string> SortByRole(List<string> channels, IReadOnlyList<ChannelDescriptor> descriptorChannels)
        {
            bool hasEncoder = channels.Any(id => QuantityOf(id, descriptorChannels) == ChannelQuantity.Encoder);
            bool hasAnalog = channels.Any(id => QuantityOf(id, descriptorChannels) == ChannelQuantity.Analog);
            if (!hasEncoder || !hasAnalog)
            {
                return channels;
            }

            // OrderBy 为稳定排序：同类别内保持原有先后（配置里的次序不被意外打乱）
            return [.. channels
                .Select((id, index) => (Id: id, Index: index))
                .OrderBy(entry => Rank(QuantityOf(entry.Id, descriptorChannels)))
                .ThenBy(entry => entry.Index)
                .Select(entry => entry.Id)];
        }

        /// <summary>角色排序权重：编码器（X 主轴）→ 模拟量（Y 力值）→ 未声明</summary>
        private static int Rank(ChannelQuantity quantity) => quantity switch
        {
            ChannelQuantity.Encoder => 0,
            ChannelQuantity.Analog => 1,
            _ => 2,
        };

        /// <summary>按 Id 查描述符声明的物理量类别（未声明/未匹配返回 Unknown）</summary>
        private static ChannelQuantity QuantityOf(string channelId, IReadOnlyList<ChannelDescriptor> channels)
            => channels.FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase))?.Quantity
               ?? ChannelQuantity.Unknown;
    }
}
