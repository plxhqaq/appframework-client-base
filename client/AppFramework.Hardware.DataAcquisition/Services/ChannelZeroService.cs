// ============================================================================
//  文件：ChannelZeroService.cs
//  说明：通道清零服务实现。由硬件配置聚合快照解析「工位 → 采集器」绑定，
//        按插件 TypeId 匹配 ICollectorChannelSource 执行清零：
//        硬件清零成功 → 软件清零值归零；通道不支持 → 回退软件清零；自动清零 →
//        不做硬件操作直接补偿（两者共用公式：新值 = 旧值 - 当前显示值，使显示归零），
//        写入 SoftwareZeroSettings。
//        采集器未连接时不写配置，仅返回 NotConnected 供界面提示。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Hardware.DataAcquisition.Services
{
    /// <inheritdoc />
    public sealed class ChannelZeroService : IChannelZeroService
    {
        private readonly IConfigManager _configManager;
        private readonly IDataCollectorManager _collectorManager;
        private readonly IReadOnlyList<ICollectorChannelSource> _channelSources;

        /// <param name="configManager">配置管理器（经硬件配置门面读四段聚合 / 读写 SoftwareZeroSettings）</param>
        /// <param name="collectorManager">采集器管理器（运行状态与连接检查）</param>
        /// <param name="channelSources">已注册的采集器通道数据源（按 TypeId 匹配清零实现）</param>
        public ChannelZeroService(
            IConfigManager configManager,
            IDataCollectorManager collectorManager,
            IEnumerable<ICollectorChannelSource> channelSources)
        {
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _collectorManager = collectorManager ?? throw new ArgumentNullException(nameof(collectorManager));
            _channelSources = channelSources?.ToList() ?? throw new ArgumentNullException(nameof(channelSources));
        }

        /// <inheritdoc />
        public async Task<ChannelZeroResult> RequestZeroAsync(string stationName, string channelId, CancellationToken cancellationToken = default)
        {
            double currentZero = 0.0;
            try
            {
                (string CollectorName, string TypeId)? binding = ResolveBinding(stationName);
                if (binding is null)
                {
                    return new ChannelZeroResult(ChannelZeroOutcome.Failed, 0.0,
                        string.Format(LanguageManager.Instance["EXC_CollectorNotFound"], stationName));
                }

                currentZero = ReadSoftwareZero(stationName, channelId);

                // 采集器未连接：仅提示未连接，不写配置、不执行硬件操作
                if (_collectorManager.GetCollector(binding.Value.CollectorName)?.State != HardwareConnectionState.Connected)
                {
                    return new ChannelZeroResult(ChannelZeroOutcome.NotConnected, currentZero, null);
                }

                ICollectorChannelSource? source = FindChannelSource(binding.Value.TypeId);
                if (source is null)
                {
                    return new ChannelZeroResult(ChannelZeroOutcome.Failed, currentZero,
                        string.Format(LanguageManager.Instance["EXC_CollectorNotFound2"], binding.Value.CollectorName));
                }

                bool hardwareZeroed = await source
                    .TryHardwareZeroAsync(binding.Value.CollectorName, channelId, cancellationToken)
                    .ConfigureAwait(false);
                if (hardwareZeroed)
                {
                    // 硬件清零已归零设备侧数据，软件清零值同步归零
                    WriteSoftwareZero(stationName, channelId, 0.0);
                    return new ChannelZeroResult(ChannelZeroOutcome.HardwareZeroed, 0.0, null);
                }

                // 回退软件清零：读取当前显示值（已换算），以补偿值使显示归零
                return CompensateSoftwareZero(source, binding.Value, stationName, channelId, currentZero,
                    ChannelZeroOutcome.SoftwareFallback);
            }
            catch (Exception ex)
            {
                return new ChannelZeroResult(ChannelZeroOutcome.Failed, currentZero, ex.Message);
            }
        }

        /// <inheritdoc />
        public Task<ChannelZeroResult> RequestAutoZeroAsync(string stationName, string channelId, CancellationToken cancellationToken = default)
        {
            double currentZero = 0.0;
            try
            {
                (string CollectorName, string TypeId)? binding = ResolveBinding(stationName);
                if (binding is null)
                {
                    return Task.FromResult(new ChannelZeroResult(ChannelZeroOutcome.Failed, 0.0,
                        string.Format(LanguageManager.Instance["EXC_CollectorNotFound"], stationName)));
                }

                currentZero = ReadSoftwareZero(stationName, channelId);

                // 采集器未连接：仅提示未连接，不写配置
                if (_collectorManager.GetCollector(binding.Value.CollectorName)?.State != HardwareConnectionState.Connected)
                {
                    return Task.FromResult(new ChannelZeroResult(ChannelZeroOutcome.NotConnected, currentZero, null));
                }

                ICollectorChannelSource? source = FindChannelSource(binding.Value.TypeId);
                if (source is null)
                {
                    return Task.FromResult(new ChannelZeroResult(ChannelZeroOutcome.Failed, currentZero,
                        string.Format(LanguageManager.Instance["EXC_CollectorNotFound2"], binding.Value.CollectorName)));
                }

                // 自动清零：与硬件清零回退同一补偿公式，差异仅在不碰设备侧数据
                return Task.FromResult(CompensateSoftwareZero(source, binding.Value, stationName, channelId,
                    currentZero, ChannelZeroOutcome.SoftwareAutoZeroed));
            }
            catch (Exception ex)
            {
                return Task.FromResult(new ChannelZeroResult(ChannelZeroOutcome.Failed, currentZero, ex.Message));
            }
        }

        /// <inheritdoc />
        public Task<ChannelZeroResult> SetSoftwareZeroAsync(string stationName, string channelId, double value, CancellationToken cancellationToken = default)
        {
            try
            {
                (string CollectorName, string TypeId)? binding = ResolveBinding(stationName);
                if (binding is null)
                {
                    return Task.FromResult(new ChannelZeroResult(ChannelZeroOutcome.Failed, 0.0,
                        string.Format(LanguageManager.Instance["EXC_CollectorNotFound"], stationName)));
                }

                // 采集器未连接：仅提示未连接，不写配置
                if (_collectorManager.GetCollector(binding.Value.CollectorName)?.State != HardwareConnectionState.Connected)
                {
                    return Task.FromResult(new ChannelZeroResult(ChannelZeroOutcome.NotConnected,
                        ReadSoftwareZero(stationName, channelId), null));
                }

                WriteSoftwareZero(stationName, channelId, value);
                return Task.FromResult(new ChannelZeroResult(ChannelZeroOutcome.SoftwareWritten, value, null));
            }
            catch (Exception ex)
            {
                return Task.FromResult(new ChannelZeroResult(ChannelZeroOutcome.Failed, 0.0, ex.Message));
            }
        }

        /// <summary>
        /// 软件清零补偿（硬件清零回退与自动清零共用）：读当前显示值（已换算），
        /// 写入补偿值使显示归零；无实时数据时返回 Failed 且不写配置。
        /// </summary>
        /// <param name="source">匹配到的采集器通道数据源</param>
        /// <param name="binding">工位绑定的采集器（名称 + 插件类型标识）</param>
        /// <param name="stationName">工位名称（配置持久化键）</param>
        /// <param name="channelId">通道 Id</param>
        /// <param name="currentZero">操作前的软件清零值</param>
        /// <param name="outcome">成功时的结果标注（区分回退与自动清零，供界面差异化提示）</param>
        private ChannelZeroResult CompensateSoftwareZero(
            ICollectorChannelSource source,
            (string CollectorName, string TypeId) binding,
            string stationName,
            string channelId,
            double currentZero,
            ChannelZeroOutcome outcome)
        {
            ChannelFrame? frame = source.ReadRealtimeSnapshot(binding.CollectorName, [channelId]);
            if (frame is null || frame.Samples.Length == 0 || frame.Samples[^1].Length == 0)
            {
                return new ChannelZeroResult(ChannelZeroOutcome.Failed, currentZero, null);
            }

            double newZero = ComputeAutoZeroValue(currentZero, frame.Samples[^1][0]);
            WriteSoftwareZero(stationName, channelId, newZero);
            return new ChannelZeroResult(outcome, newZero, null);
        }

        /// <summary>
        /// 自动清零补偿值：显示值 = 原始值 × 系数 + 清零值，要令显示归零则新清零值 = 旧清零值 - 当前显示值
        /// （与系数无关，故系数非 1 时同样成立）。纯函数，供测试直接校验（G1-7）。
        /// </summary>
        /// <param name="currentZero">操作前已生效的软件清零值</param>
        /// <param name="currentDisplayValue">当前显示值（已含旧清零值）</param>
        internal static double ComputeAutoZeroValue(double currentZero, double currentDisplayValue)
            => currentZero - currentDisplayValue;

        /// <summary>
        /// 由硬件配置聚合快照解析工位绑定的采集器（名称 + 插件类型标识）。
        /// 工位名匹配规则与编排一致（空名 → Station{index}，忽略大小写）；
        /// 采集器引用空/无效 → 回退第一个采集器（对齐编排回退规则）。
        /// </summary>
        private (string CollectorName, string TypeId)? ResolveBinding(string stationName)
        {
            if (string.IsNullOrWhiteSpace(stationName))
            {
                return null;
            }

            HardwareSettings hardware = _configManager.ReadHardware();

            StationHardwareConfig? matched = null;
            int count = Math.Max(1, hardware.StationCount);
            for (int i = 1; i <= count; i++)
            {
                StationHardwareConfig config = i <= hardware.Stations.Count
                    ? hardware.Stations[i - 1]
                    : new StationHardwareConfig { StationName = $"Station{i}" };
                string name = string.IsNullOrWhiteSpace(config.StationName) ? $"Station{i}" : config.StationName;
                if (string.Equals(name, stationName, StringComparison.OrdinalIgnoreCase))
                {
                    matched = config;
                    break;
                }
            }

            if (matched is null)
            {
                return null;
            }

            CollectorConfig? collector = hardware.Collectors
                .FirstOrDefault(c => string.Equals(c.Name, matched.CollectorName, StringComparison.OrdinalIgnoreCase))
                ?? hardware.Collectors.FirstOrDefault();
            return collector is null ? null : (collector.Name, collector.TypeId);
        }

        /// <summary>按插件类型标识匹配通道数据源（忽略大小写）</summary>
        private ICollectorChannelSource? FindChannelSource(string typeId)
        {
            foreach (ICollectorChannelSource source in _channelSources)
            {
                if (string.Equals(source.TypeId, typeId, StringComparison.OrdinalIgnoreCase))
                {
                    return source;
                }
            }

            return null;
        }

        /// <summary>读取指定工位通道的软件清零值（未配置返回 0.0）。逐帧/逐通道只读，用作用域回调 Peek 避免拷贝开销且不交出处。</summary>
        private double ReadSoftwareZero(string stationName, string channelId)
            => _configManager.Peek<SoftwareZeroSettings, double>(z => z.GetValue(stationName, channelId));

        /// <summary>写入指定工位通道的软件清零值并持久化</summary>
        private void WriteSoftwareZero(string stationName, string channelId, double value)
            => _configManager.Update<SoftwareZeroSettings>(s => s.SetValue(stationName, channelId, value));
    }
}
