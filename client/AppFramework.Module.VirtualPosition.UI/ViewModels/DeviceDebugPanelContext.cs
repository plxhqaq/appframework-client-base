// ============================================================================
//  文件：DeviceDebugPanelContext.cs
//  说明：虚位测试设备调试卡片的「服务上下文」（镜像 TorqueTest 同名上下文并叠加 WS3）。
//        原整页 DeviceDebugViewModel 承担的共享依赖（运行时枚举、清零服务、配置管理、
//        采集器插件/通道源）与数据助手收敛于此，由模块描述符经组合根解析后注入卡片 VM；
//        另含 WS3 解锁宽限所需的软件设置读写。卡片 VM 不再依赖整页 VM（旧 owner）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Module.VirtualPosition.UI.ViewModels
{
    /// <summary>
    /// 虚位测试设备调试卡片的服务上下文：封装跨卡片共享的配置/清零/采集依赖与数据助手。
    /// 由 <see cref="VirtualPositionModuleDescriptor.CreateDeviceDebugPanel"/> 用组合根解析后注入卡片 VM。
    /// </summary>
    public sealed class VirtualPositionDebugPanelContext
    {
        private readonly IStationRuntimeProvider _provider;
        private readonly IChannelZeroService _channelZeroService;
        private readonly IConfigManager _configManager;
        private readonly IReadOnlyList<ICollectorPluginDescriptor> _collectorPlugins;
        private readonly IReadOnlyList<ICollectorChannelSource> _channelSources;

        public VirtualPositionDebugPanelContext(
            IStationRuntimeProvider provider,
            IChannelZeroService channelZeroService,
            IConfigManager configManager,
            IEnumerable<ICollectorPluginDescriptor> collectorPlugins,
            IEnumerable<ICollectorChannelSource> channelSources)
        {
            _provider = provider ?? throw new ArgumentNullException(nameof(provider));
            _channelZeroService = channelZeroService ?? throw new ArgumentNullException(nameof(channelZeroService));
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _collectorPlugins = collectorPlugins?.ToList() ?? throw new ArgumentNullException(nameof(collectorPlugins));
            _channelSources = channelSources?.ToList() ?? throw new ArgumentNullException(nameof(channelSources));
        }

        /// <summary>获取工位虚位测试上下文（未初始化/不存在返回 null）</summary>
        internal VirtualPositionContext? GetVirtualPositionContext(string stationName)
            => _provider.GetRuntime(stationName) as VirtualPositionContext;

        /// <summary>通道清零服务（卡片清零命令使用）</summary>
        internal IChannelZeroService ZeroService => _channelZeroService;

        /// <summary>读取当前软件配置（解锁宽限秒数/开关回落用）</summary>
        internal SoftwareSettings ReadSoftwareSettings()
            => _configManager.Get<SoftwareSettings>() ?? new SoftwareSettings();

        /// <summary>读取指定采集器指定通道的最新实时快照（无数据/未注册/异常返回 null）</summary>
        internal ChannelFrame? ReadRealtimeSnapshot(string collectorName, IReadOnlyList<string> channels)
        {
            ICollectorChannelSource? source = FindChannelSource(collectorName);
            if (source is null || channels.Count == 0)
            {
                return null;
            }

            try
            {
                return source.ReadRealtimeSnapshot(collectorName, channels);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"读取采集器 {collectorName} 实时快照失败：{ex.Message}", ex, "DeviceDebug", category: LogCategory.Device);
                return null;
            }
        }

        /// <summary>按采集器名称匹配通道数据源（经采集器段 CollectorSettings 取插件类型；未匹配返回 null）</summary>
        private ICollectorChannelSource? FindChannelSource(string collectorName)
        {
            CollectorConfig? config = FindCollectorConfig(collectorName);
            if (config is null)
            {
                return null;
            }

            foreach (ICollectorChannelSource source in _channelSources)
            {
                if (string.Equals(source.TypeId, config.TypeId, StringComparison.OrdinalIgnoreCase))
                {
                    return source;
                }
            }

            return null;
        }

        /// <summary>解析通道显示名（采集器配置的自定义名优先，描述符本地化默认名兜底）</summary>
        internal string ResolveChannelDisplayName(string collectorName, string channelId)
        {
            CollectorConfig? config = FindCollectorConfig(collectorName);
            if (config is not null &&
                config.ChannelDisplayNames.TryGetValue(channelId, out string? custom) &&
                !string.IsNullOrWhiteSpace(custom))
            {
                return custom;
            }

            ICollectorPluginDescriptor? descriptor = config is null
                ? null
                : _collectorPlugins.FirstOrDefault(d => string.Equals(d.TypeId, config.TypeId, StringComparison.OrdinalIgnoreCase));
            ChannelDescriptor? channel = descriptor?.Channels
                .FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase));
            return channel is null ? channelId : LanguageManager.Instance[channel.DisplayNameKey];
        }

        /// <summary>读取工位通道的换算系数（未配置返回 1.0）。逐通道只读，用作用域回调 Peek 避免拷贝开销且不交出处。</summary>
        internal double ReadCoefficient(string stationName, string channelId)
            => _configManager.Peek<ChannelCoefficientSettings, double>(c => c.GetValue(stationName, channelId));

        /// <summary>读取工位通道的软件清零值（未配置返回 0.0）。逐通道只读，用作用域回调 Peek 避免拷贝开销且不交出处。</summary>
        internal double ReadSoftwareZero(string stationName, string channelId)
            => _configManager.Peek<SoftwareZeroSettings, double>(z => z.GetValue(stationName, channelId));

        /// <summary>提交换算系数：落盘并刷新运行时换算表（下个刷新周期生效）</summary>
        internal async Task SubmitCoefficientAsync(string stationName, string channelId, double value)
        {
            await _configManager.UpdateAsync<ChannelCoefficientSettings>(
                c => c.SetValue(stationName, channelId, value)).ConfigureAwait(true);
            _provider.RefreshChannelScaling();
        }

        /// <summary>刷新运行时换算表（清零操作写入配置后调用）</summary>
        internal void ApplyChannelScaling() => _provider.RefreshChannelScaling();

        /// <summary>读取指定采集器通道已配置的显示单位覆盖（未配置返回 null，由调用方回退插件默认单位）。纯显示层，不影响换算表。</summary>
        internal string? ReadDisplayUnit(string collectorName, string channelId)
            => _configManager.Peek<ChannelDisplayUnitSettings, string?>(u => u.GetValue(collectorName, channelId));

        /// <summary>解析通道插件声明的默认单位（经采集器插件描述符取 <c>ChannelDescriptor.DefaultUnit</c>；无匹配返回 null）</summary>
        internal string? ResolveDefaultUnit(string collectorName, string channelId)
        {
            CollectorConfig? config = FindCollectorConfig(collectorName);
            ICollectorPluginDescriptor? descriptor = config is null
                ? null
                : _collectorPlugins.FirstOrDefault(d => string.Equals(d.TypeId, config.TypeId, StringComparison.OrdinalIgnoreCase));
            return descriptor?.Channels
                .FirstOrDefault(c => string.Equals(c.Id, channelId, StringComparison.OrdinalIgnoreCase))?.DefaultUnit;
        }

        /// <summary>按名称查找采集器实例配置（忽略大小写；未匹配返回 null）</summary>
        private CollectorConfig? FindCollectorConfig(string collectorName)
        {
            // 只读查找插件类型：作用域回调内完成查找，不交出 CollectorSettings 本体（K8 强约束）。
            return _configManager.Peek<CollectorSettings, CollectorConfig?>(s =>
            {
                List<CollectorConfig> collectors = s.Collectors ?? [];
                return string.IsNullOrWhiteSpace(collectorName)
                    ? null
                    : collectors.FirstOrDefault(c =>
                        string.Equals(c.Name, collectorName, StringComparison.OrdinalIgnoreCase));
            });
        }
    }
}
