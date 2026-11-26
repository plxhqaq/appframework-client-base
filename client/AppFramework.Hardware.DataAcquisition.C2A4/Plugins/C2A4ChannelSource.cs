// ============================================================================
//  文件：C2A4ChannelSource.cs
//  说明：C2A4 通道数据源（实现 ICollectorChannelSource）。订阅 C2A4 实时帧事件总线，
//        对外提供：按工位绑定有序通道逐帧交付（Subscribe）；各采集器最新帧常驻缓存与
//        实时快照读取（ReadRealtimeSnapshot）；编码器硬件清零（TryHardwareZeroAsync，
//        模拟量通道不支持→返回 false 由框架回退软件清零）。
//        与 Fy072ChannelSource 结构一致；绑定对象不可变，Update 以 volatile 引用替换。
// ============================================================================

using System.Collections.Concurrent;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.Models;
using AppFramework.Hardware.DataAcquisition.Models;
using AppFramework.Hardware.DataAcquisition.Plugins;

namespace AppFramework.Hardware.DataAcquisition.C2A4.Plugins;

/// <summary>
/// C2A4 通道数据源：将实时帧采样按通道选择封装为按帧交付的多通道数据。
/// </summary>
public sealed class C2A4ChannelSource : ICollectorChannelSource, IDisposable
{
    private readonly IDataEventBus<C2A4DataFrame> _eventBus;
    private readonly IDataCollectorManager _collectorManager;

    // 各采集器最新样本帧常驻缓存（构造时自订阅总线填充；总线数据已为换算后物理值）
    private readonly ConcurrentDictionary<string, C2A4Sample[]> _latestSamples = new(StringComparer.OrdinalIgnoreCase);
    private readonly IDisposable _snapshotSubscription;
    private int _disposed;

    /// <param name="eventBus">C2A4 实时数据事件总线</param>
    /// <param name="collectorManager">采集器管理器（硬件清零时获取采集器实例）</param>
    public C2A4ChannelSource(IDataEventBus<C2A4DataFrame> eventBus, IDataCollectorManager collectorManager)
    {
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        _collectorManager = collectorManager ?? throw new ArgumentNullException(nameof(collectorManager));

        // 构造时自订阅总线：常驻缓存各采集器最新样本帧（调试页快照不依赖工位订阅存在）
        _snapshotSubscription = eventBus.Subscribe(OnDataFrame);
    }

    /// <inheritdoc />
    public string TypeId => HardwareDeviceTypes.C2A4;

    /// <inheritdoc />
    public IMultiChannelSubscription Subscribe(string collectorName, IReadOnlyList<string> channels,
        Action<ChannelFrame> onFrame)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectorName);
        ArgumentNullException.ThrowIfNull(channels);
        ArgumentNullException.ThrowIfNull(onFrame);
        ValidateChannels(channels);

        return new C2A4Subscription(_eventBus, collectorName, channels, onFrame);
    }

    /// <inheritdoc />
    public Task<bool> TryHardwareZeroAsync(string collectorName, string channelId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectorName);
        ValidateChannels([channelId]);
        cancellationToken.ThrowIfCancellationRequested();

        C2A4Collector? collector = _collectorManager.GetCollector<C2A4Collector>(collectorName);
        if (collector is null)
        {
            throw new InvalidOperationException(
                string.Format(LanguageManager.Instance["EXC_CollectorNotFound"], collectorName));
        }

        // 仅编码器通道支持硬件清零；模拟量通道不支持（返回 false 由框架回退软件清零）
        bool done = collector.TryEncoderZero(channelId);
        return Task.FromResult(done);
    }

    /// <inheritdoc />
    public ChannelFrame? ReadRealtimeSnapshot(string collectorName, IReadOnlyList<string> channels)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectorName);
        ArgumentNullException.ThrowIfNull(channels);

        return _latestSamples.TryGetValue(collectorName, out C2A4Sample[]? samples)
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

    /// <summary>快照缓存回调：记录各来源采集器的最新一帧样本</summary>
    private void OnDataFrame(DataCollectorRecord<C2A4DataFrame> record)
    {
        if (Volatile.Read(ref _disposed) == 1)
        {
            return;
        }

        C2A4Sample[]? samples = record.Data.Samples;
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
            if (C2A4Channels.IndexOf(channel) < 0)
            {
                throw new ArgumentException(
                    string.Format(LanguageManager.Instance["EXC_ChannelInvalid"], channel, HardwareDeviceTypes.C2A4));
            }
        }
    }

    /// <summary>按通道列表从采样组逐点提取，构造帧对象</summary>
    private static ChannelFrame BuildFrame(string collectorName, IReadOnlyList<string> channels, C2A4Sample[] samples)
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

    /// <summary>按通道 Id 从 6 值采样中提取数值（索引序与 C2A4Channels.All 一致）</summary>
    private static double Extract(string channel, C2A4Sample sample)
    {
        // 阶段 2（性能优化 B2）：sample.Physical 已内联为 6 个值字段，改走 PhysicalAt（越界自然返 0，
        // 保留原物理值缺失时回 0 的语义）。
        int index = C2A4Channels.IndexOf(channel);
        return index < 0 ? 0 : sample.PhysicalAt(index);
    }

    /// <summary>
    /// 订阅句柄：总线订阅仅建立一次；绑定为不可变对象，Update 以 volatile 替换新绑定。
    /// </summary>
    private sealed class C2A4Subscription : IMultiChannelSubscription
    {
        private readonly Action<ChannelFrame> _onFrame;
        private readonly IDisposable _busSubscription;
        private Binding _binding;
        private int _disposed;

        public C2A4Subscription(IDataEventBus<C2A4DataFrame> eventBus, string collectorName,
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
        private void OnDataFrame(DataCollectorRecord<C2A4DataFrame> record)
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

            C2A4Sample[]? samples = record.Data.Samples;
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
