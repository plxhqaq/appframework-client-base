// ============================================================================
//  文件：StationChannelReadout.cs
//  说明：虚位测试主页顶部「实时通道读数」卡片的数据来源（镜像 TorqueTest 同名实现）。
//        与设备调试卡片同源：工位绑定采集器的实时快照
//        （ICollectorChannelSource.ReadRealtimeSnapshot）+ 同一套通道显示名/显示单位
//        解析与数值格式化，保证主页读数与调试页逐字一致。
// ============================================================================

using System.Globalization;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Module.VirtualPosition.UI.ViewModels
{
    /// <summary>
    /// 双通道实时读数（供宿主共享主页顶部卡片渲染）：每轮刷新读取工位绑定采集器的
    /// 最新帧，取前两个绑定通道（X/Y）。
    /// </summary>
    internal sealed class VirtualPositionStationChannelReadout : IStationChannelReadout
    {
        /// <summary>卡片最多展示的通道数（卡片高度两行，与工位码同高）</summary>
        private const int MaxChannels = 2;

        /// <summary>无数据占位文本（与设备调试页同口径）</summary>
        private const string NoDataText = "--";

        private readonly string _stationName;
        private readonly VirtualPositionDebugPanelContext _context;

        internal VirtualPositionStationChannelReadout(string stationName, VirtualPositionDebugPanelContext context)
        {
            _stationName = stationName;
            _context = context ?? throw new ArgumentNullException(nameof(context));
        }

        /// <inheritdoc />
        public IReadOnlyList<StationChannelReading> Read()
        {
            VirtualPositionContext? context = _context.GetVirtualPositionContext(_stationName);
            string? collectorName = context?.BoundCollectorName;
            IReadOnlyList<string> channels = context?.BoundChannels ?? [];
            if (collectorName is null || channels.Count == 0)
            {
                // 未绑定通道：宿主据此隐藏卡片
                return [];
            }

            int count = Math.Min(channels.Count, MaxChannels);
            string[] channelIds = [.. channels.Take(count)];
            ChannelFrame? frame = _context.ReadRealtimeSnapshot(collectorName, channelIds);
            double[]? latest = frame is { Samples.Length: > 0 } ? frame.Samples[^1] : null;

            List<StationChannelReading> readings = new(count);
            for (int i = 0; i < count; i++)
            {
                string channelId = channelIds[i];
                string label = _context.ResolveChannelDisplayName(collectorName, channelId);
                string unit = _context.ReadDisplayUnit(collectorName, channelId)
                    ?? _context.ResolveDefaultUnit(collectorName, channelId)
                    ?? string.Empty;
                string valueText = latest is not null && i < latest.Length
                    ? FormatNumber(latest[i]) + BuildUnitSuffix(unit)
                    : NoDataText;
                readings.Add(new StationChannelReading(label, valueText));
            }

            return readings;
        }

        /// <summary>数值格式化（最多 5 位小数，去尾随零；与设备调试页同口径）</summary>
        private static string FormatNumber(double value)
            => value.ToString("0.#####", CultureInfo.InvariantCulture);

        /// <summary>单位后缀拼装（空白单位不留后缀）</summary>
        private static string BuildUnitSuffix(string unit)
        {
            string trimmed = unit.Trim();
            return trimmed.Length == 0 ? string.Empty : " " + trimmed;
        }
    }
}
