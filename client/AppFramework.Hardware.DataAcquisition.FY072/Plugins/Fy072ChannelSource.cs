// ============================================================================
//  文件：Fy072ChannelSource.cs
//  说明：FY072 通道数据源。订阅 FY072 UDP 实时数据帧事件总线，对外提供：
//        - 按工位绑定的有序通道列表逐帧交付数据（Subscribe）；
//        - 各采集器最新样本帧常驻缓存与实时快照读取（ReadRealtimeSnapshot，
//          构造时自订阅总线，不依赖工位订阅存在；总线数据已为换算后物理值）；
//        - 硬件清零（TryHardwareZeroAsync：编码器/重量分别下发 UDP 清零指令）。
//        绑定对象不可变，Update 时以 volatile 引用替换实现实时重绑（同类型内）。
// ============================================================================

using System.Collections.Concurrent;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.FY072.Models;
using AppFramework.Hardware.DataAcquisition.Models;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Hardware.DataAcquisition.FY072.Plugins;

/// <summary>
/// FY072 通道数据源：将实时帧采样组按通道选择封装为按帧交付的多通道数据，
/// 通道选择与数据源过滤均由本类封装，上层（工位状态机/设备调试页）只消费帧对象。
/// </summary>
public sealed class Fy072ChannelSource : ICollectorChannelSource, IDisposable
{
    private readonly IDataEventBus<RealtimeDataFrame> _eventBus;
    private readonly IDataCollectorManager _collectorManager;

    // 各采集器最新样本帧常驻缓存（构造时自订阅总线填充；总线数据已为换算后物理值）
    private readonly ConcurrentDictionary<string, RealtimeSample[]> _latestSamples = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDisposable _snapshotSubscription;
    private int _disposed;

    /// <param name="eventBus">FY072 实时数据事件总线</param>
    /// <param name="collectorManager">采集器管理器（硬件清零时获取采集器实例）</param>
    public Fy072ChannelSource(IDataEventBus<RealtimeDataFrame> eventBus, IDataCollectorManager collectorManager)
    {
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _collectorManager = collectorManager ?? throw new ArgumentNullException(nameof(collectorManager));

        // 构造时自订阅总线：常驻缓存各采集器最新样本帧（调试页快照不依赖工位订阅存在）
        _snapshotSubscription = eventBus.Subscribe(OnDataFrame);
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.Fy072;

    /// <inheritdoc />
    public IMultiChannelSubscription Subscribe(string collectorName, IReadOnlyList<string> channels,
        Action<ChannelFrame> onFrame)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectorName);
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(onFrame);
        ValidateChannels(channels);

        return new Fy072Subscription(_eventBus, collectorName, channels, onFrame);
    }

    /// <inheritdoc />
    public async Task<bool> TryHardwareZeroAsync(string collectorName, string channelId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectorName);
        ValidateChannels([channelId]);

        Fy072UdpCollector? collector = _collectorManager.GetCollector<Fy072UdpCollector>(collectorName);
        if (collector is null)
        {
            throw new InvalidOperationException(
                string.Format(LanguageManager.Instance["EXC_CollectorNotFound"], collectorName));
        }

        cancellationToken.ThrowIfCancellationRequested();

        // FY072 两个通道均支持硬件清零（UDP 控制命令），恒返回 true
        if (channelId == Fy072Channels.Encoder)
        {
            await collector.SendEncoderZeroAsync().ConfigureAwait(false);
        }
        else
        {
            await collector.SendWeightZeroAsync().ConfigureAwait(false);
        }

        return true;
    }

    /// <inheritdoc />
    public ChannelFrame? ReadRealtimeSnapshot(string collectorName, IReadOnlyList<string> channels)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectorName);
        ArgumentNullException.ThrowIfNull(channels);

        return _latestSamples.TryGetValue(collectorName, out RealtimeSample[]? samples)
            ? BuildFrame(collectorName, channels, samples)
            : null;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        _snapshotSubscription.Dispose();
    }

    /// <summary>快照缓存回调：记录各来源采集器的最新一帧样本（总线数据已为换算后物理值）</summary>
    private void OnDataFrame(DataCollectorRecord<RealtimeDataFrame> record)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        RealtimeSample[]? samples = record.Data.Samples;
        if (samples is null || samples.Length == 0)
        {
            return;
        }

        _latestSamples[record.Source] = samples;
    }

    /// <summary>校验通道 Id 属于本插件描述符声明（非法即抛本地化异常）</summary>
    private static void ValidateChannels(IReadOnlyList<string> channels)
    {
        foreach (string channel in channels)
        {
            if (channel is not (Fy072Channels.Encoder or Fy072Channels.Weight))
            {
                throw new ArgumentException(
                    string.Format(LanguageManager.Instance["EXC_ChannelInvalid"], channel, HardwareDeviceTypes.Fy072));
            }
        }
    }

    /// <summary>按通道列表从采样组逐点提取，构造帧对象（同一采样点各通道值同源配对）</summary>
    private static ChannelFrame BuildFrame(string collectorName, IReadOnlyList<string> channels, RealtimeSample[] samples)
    {
        string[] channelIds = channels.ToArray();
        var sampleValues = new double[samples.Length][];
        for (int i = 0; i < samples.Length; i++)
        {
            double[] values = new double[channelIds.Length];
            for (int c = 0; c < channelIds.Length; c++)
            {
                values[c] = Extract(channelIds[c], samples[i]);
            }
            sampleValues[i] = values;
        }

        return new ChannelFrame(collectorName, channelIds, sampleValues);
    }

    /// <summary>按通道 Id 从采样中提取数值</summary>
    private static double Extract(string channel, RealtimeSample sample)
    {
        return channel switch
        {
            Fy072Channels.Encoder => sample.Encoder,
            _ => sample.Weight
        };
    }

    /// <summary>
    /// 订阅句柄：总线订阅仅建立一次；绑定（采集器名称 + 有序通道列表）为不可变对象，
    /// Update 以 volatile 替换新绑定，分发线程读到的始终是完整一致的快照。
    /// </summary>
    private sealed class Fy072Subscription : IMultiChannelSubscription
    {
        private readonly Action<ChannelFrame> _onFrame;
        private readonly IDisposable _busSubscription;
        private Binding _binding;
        private int _disposed;

        public Fy072Subscription(IDataEventBus<RealtimeDataFrame> eventBus, string collectorName,
            IReadOnlyList<string> channels, Action<ChannelFrame> onFrame)
        {
            _onFrame = onFrame;
            _binding = new Binding(collectorName, channels.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            _busSubscription = eventBus.Subscribe(OnDataFrame);
        }

        /// <inheritdoc />
        public void Update(string collectorName, IReadOnlyList<string> channels)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
            ArgumentException.ThrowIfNullOrWhiteSpace(collectorName);
            ArgumentNullException.ThrowIfNull(channels);
            ValidateChannels(channels);

            Volatile.Write(ref _binding,
                new Binding(collectorName, channels.Distinct(StringComparer.OrdinalIgnoreCase).ToArray()));
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            _busSubscription.Dispose();
        }

        /// <summary>总线回调：按来源过滤采集器，逐采样点按通道顺序取值，整帧一次交付。</summary>
        private void OnDataFrame(DataCollectorRecord<RealtimeDataFrame> record)
        {
            if (Volatile.Read(ref _disposed) == 1)
            {
                return;
            }

            Binding binding = Volatile.Read(ref _binding);
            if (!string.Equals(record.Source, binding.CollectorName, StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            RealtimeSample[]? samples = record.Data.Samples;
            if (samples is null || samples.Length == 0)
            {
                return;
            }

            _onFrame(BuildFrame(binding.CollectorName, binding.ChannelIds, samples));
        }

        /// <summary>不可变绑定快照（采集器名称 + 有序通道 Id 数组）</summary>
        private sealed record Binding(string CollectorName, string[] ChannelIds);
    }
}
