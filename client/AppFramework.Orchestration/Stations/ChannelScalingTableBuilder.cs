using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>
    /// 通道换算表派生器（G5-4 拆分自 <see cref="StationOrchestrator"/> 的「通道换算表派生」职责）。
    /// 纯函数式：入参为「已解析的工位↔采集器通道绑定」序列与换算/清零取值回调，产出 <see cref="ChannelScalingEntry"/> 列表；
    /// 不读配置、不触碰服务/运行时——配置取值（<c>IConfigManager.Peek</c>）与落库（<c>IChannelScalingService.ReplaceAll</c>）
    /// 仍由各调用方承担。逻辑与拆分前逐字一致：同一「采集器+通道」被多工位映射时后者覆盖并告警，条目顺序与拆分前相同。
    /// </summary>
    internal sealed class ChannelScalingTableBuilder
    {
        /// <summary>
        /// 依据工位通道绑定派生换算表条目。
        /// </summary>
        /// <param name="stationBindings">有序的 (工位名, 采集器通道绑定) 序列（绑定为 null 的工位应由调用方先行剔除）</param>
        /// <param name="resolveScaling">按 (工位名, 通道 Id) 取换算系数与清零值（拆分前的配置 Peek 语义，由调用方注入）</param>
        public List<ChannelScalingEntry> Build(
            IEnumerable<(string StationName, StationCollectorBinding Binding)> stationBindings,
            Func<string, string, (double Scale, double Zero)> resolveScaling)
        {
            ArgumentNullException.ThrowIfNull(stationBindings);
            ArgumentNullException.ThrowIfNull(resolveScaling);

            List<ChannelScalingEntry> entries = [];
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, string> owners = new(StringComparer.OrdinalIgnoreCase);
            List<string> conflicts = [];
            foreach ((string stationName, StationCollectorBinding binding) in stationBindings)
            {
                foreach (string channelId in binding.Channels)
                {
                    string key = $"{binding.CollectorName}|{channelId}";
                    if (seen.Add(key))
                    {
                        owners[key] = stationName;
                    }
                    else
                    {
                        // 同一「采集器+通道」被多工位映射：后者覆盖。此处只登记冲突，
                        // 循环末尾汇总一条——逐条 Warn 会随通道数放大成噪音（现场单日数百条）
                        string overwritten = owners.TryGetValue(key, out string? owner) ? owner : stationName;
                        conflicts.Add($"{binding.CollectorName}/{channelId}/{overwritten}");
                    }

                    (double scale, double zero) = resolveScaling(stationName, channelId);
                    entries.Add(new ChannelScalingEntry(binding.CollectorName, channelId, scale, zero));
                }
            }

            if (conflicts.Count > 0)
            {
                string sample = string.Join("、", conflicts.Take(3));
                string suffix = conflicts.Count > 3 ? " 等" : string.Empty;
                AppLogger.Warn(
                    $"通道换算冲突：{conflicts.Count} 个采集器通道被多工位映射，后映射的换算参数覆盖先前设置（采集器/通道/被覆盖工位：{sample}{suffix}）",
                    "Station",
                    category: LogCategory.Config);
            }

            return entries;
        }
    }
}
