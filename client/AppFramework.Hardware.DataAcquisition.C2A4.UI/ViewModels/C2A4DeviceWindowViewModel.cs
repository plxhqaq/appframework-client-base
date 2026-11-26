// ============================================================================
//  文件：C2A4DeviceWindowViewModel.cs
//  说明：C2A4 采集卡自定义功能页内容 VM（每设备一实例，随窗口打开创建、关闭释放）。
//        - 6 通道实时值卡片 + 采样率：以 ~80ms 轮询采集器原始快照（未换算直出值），按帧时间戳去重。
//        - 单图 6 色曲线：每通道环形缓冲上限 20000 点，X=累计采样序号、Y=通道值；CurveInvalidated 通知 View 拉取重绘。
//        - 每通道 IsVisible 供右侧开关绑定；View 依此调 ScottPlotChartControl.SetCurveVisible 即时显隐。
//        无采集器实例（设备未装配/未连接）时优雅降级：不建定时器，卡片显示 --。
//        阶段 1（性能优化 A2）：把 Poll 里的读快照/字符串格式化/环形裁剪移出 UI 线程，
//        只在 Dispatcher 上执行 PropertyChanged 赋值与 CurveInvalidated 事件触发；SemaphoreSlim
//        门闸保证同一次 Tick 不与下一 Tick 并发（Poll 内含 20000 点裁剪，偶发耗时会击穿 80ms 间隔）。
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.C2A4.Plugins;
using AppFramework.Hardware.DataAcquisition.Plugins;
using ReactiveUI;

namespace AppFramework.Hardware.DataAcquisition.C2A4.UI.ViewModels;

/// <summary>
/// C2A4 功能页内容 ViewModel（6 通道实时值 + 单图 6 色曲线 + 逐通道显隐）。
/// </summary>
public sealed class C2A4DeviceWindowViewModel : ViewModelBase, IDisposable
{
    /// <summary>每通道曲线点数上限（超出丢弃最旧点）</summary>
    public const int MaxPoints = 20000;

    /// <summary>原始快照轮询间隔（ms）</summary>
    private const int PollIntervalMs = 80;

    private const string Placeholder = "--";

    /// <summary>6 色固定调色板（区分明显，索引与 <see cref="C2A4Channels.All"/> 对齐）</summary>
    private static readonly string[] Palette =
    [
        "#E64340", "#F37B1D", "#F6C027", "#2AB55C", "#1677FF", "#8A5CF6"
    ];

    private readonly C2A4Collector? _collector;
    private readonly DispatcherTimer? _timer;
    // 曲线数据结构（_xs / _series / _sampleCursor / _lastStamp）由 _curveLock 保护，
    // Poll 后台线程与 UI 线程的 CurveX/GetCurveValues/ClearCurve 都可能并发访问。
    private readonly object _curveLock = new();
    // 门闸：Tick 若发现上一轮 Poll 还没结束就直接跳过本轮，不排队堆积。
    private readonly SemaphoreSlim _pollGate = new(1, 1);
    private readonly List<double> _xs = [];
    private readonly List<double>[] _series;
    private DateTimeOffset _lastStamp;
    private long _sampleCursor;
    private bool _disposed;

    private string _sampleRateText = Placeholder;
    private string _statusMessage = string.Empty;

    /// <summary>曲线数据更新（View 代码后置订阅后拉取 <see cref="CurveX"/>/<see cref="GetCurveValues"/> 重绘）。</summary>
    public event EventHandler? CurveInvalidated;

    /// <param name="device">目标 C2A4 采集器设备</param>
    /// <param name="collectorManager">采集器管理器（按名取 C2A4Collector 实例）</param>
    public C2A4DeviceWindowViewModel(IHardwareDevice device, IDataCollectorManager collectorManager)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(collectorManager);
        _collector = collectorManager.GetCollector<C2A4Collector>(device.Name);

        string[] channelIds = C2A4Channels.All;
        _series = new List<double>[channelIds.Length];
        for (int i = 0; i < channelIds.Length; i++)
        {
            _series[i] = [];
            Channels.Add(new C2A4ChannelItem(
                i,
                channelIds[i],
                Tr($"HSW_Channel{channelIds[i]}"),
                Palette[i % Palette.Length]));
        }

        if (_collector is not null)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PollIntervalMs) };
            // 阶段 1（性能优化 A2）：Tick 改为 fire-and-forget 到线程池执行 PollCore；
            // SemaphoreSlim 保证同一时刻最多一个 PollCore 在跑，UI 更新通过 Dispatcher.BeginInvoke 回主线程。
            _timer.Tick += (_, _) => _ = PollOnceAsync();
            _timer.Start();
        }
        else
        {
            StatusMessage = Tr("DH_C2A4_NoCollector");
        }
    }

    /// <summary>设备实例名（页头显示）</summary>
    public string DeviceName => _collector?.Name ?? string.Empty;

    /// <summary>是否取到采集器实例（false 时卡片显示 --、曲线为空）</summary>
    public bool HasCollector => _collector is not null;

    /// <summary>6 通道卡片项（实时值 + 显隐开关）</summary>
    public ObservableCollection<C2A4ChannelItem> Channels { get; } = [];

    /// <summary>采样率文本</summary>
    public string SampleRateText
    {
        get => _sampleRateText;
        private set => this.RaiseAndSetIfChanged(ref _sampleRateText, value);
    }

    /// <summary>状态/提示消息</summary>
    public string StatusMessage
    {
        get => _statusMessage;
        private set => this.RaiseAndSetIfChanged(ref _statusMessage, value);
    }

    /// <summary>当前曲线 X 数组（累计采样序号，6 通道共用）。UI 线程读，快照复制。</summary>
    public double[] CurveX
    {
        get { lock (_curveLock) return _xs.ToArray(); }
    }

    /// <summary>取指定通道索引的曲线 Y 数组（快照复制）。</summary>
    public double[] GetCurveValues(int channelIndex)
    {
        lock (_curveLock)
        {
            return channelIndex >= 0 && channelIndex < _series.Length
                ? _series[channelIndex].ToArray()
                : Array.Empty<double>();
        }
    }

    /// <summary>
    /// Tick 处理器入口：拿不到门闸（上一轮还在跑）就直接跳过本轮；否则丢线程池执行 PollCore。
    /// </summary>
    private async Task PollOnceAsync()
    {
        if (_disposed) return;
        if (!await _pollGate.WaitAsync(0).ConfigureAwait(false))
        {
            return; // 上一轮未结束：跳过本轮，避免排队堆积
        }

        try
        {
            await Task.Run(PollCore).ConfigureAwait(false);
        }
        catch (Exception ex)
            // 阶段 1 A2：Poll 后台化后异常不再自然弹到 UI 线程；捕获并记状态，避免定时器停摆
            // 静默失败——沿用既有 StatusMessage 通道，不引入新告警面。
            {
                MarshalToUi(() => StatusMessage = ex.Message);
            }
            finally
            {
                // Dispose 与 Release 竞态时可能拿到已 Dispose 的门闸；忽略即可（Poll 本体已结束）。
                try { _pollGate.Release(); } catch (ObjectDisposedException) { }
            }
    }

    /// <summary>
    /// 后台线程执行的重活：读快照、去重、写曲线缓冲、环形裁剪、字符串格式化。
    /// 只在最后把 UI 绑定属性的一次批量赋值 dispatch 回 Dispatcher。
    /// </summary>
    private void PollCore()
    {
        RawChannelSnapshot? snap = _collector?.ReadRawSnapshot();
        if (snap is null)
        {
            return;
        }

        // 局部缓冲：先在后台准备要刷到 UI 的字符串，最后一次性交给 Dispatcher，
        // 避免后台线程直接触发 PropertyChanged（WPF 绑定跨线程 marshaling 成本高）。
        string?[] newTexts = new string?[Channels.Count];

        lock (_curveLock)
        {
            if (snap.Timestamp == _lastStamp)
            {
                return;
            }

            _lastStamp = snap.Timestamp;
            long x = _sampleCursor++;
            _xs.Add(x);

            foreach (RawChannelValue channel in snap.Channels)
            {
                int index = C2A4Channels.IndexOf(channel.ChannelId);
                if (index < 0 || index >= _series.Length)
                {
                    continue;
                }

                _series[index].Add(channel.RawValue);
                newTexts[index] = channel.RawValue.ToString("0.###", CultureInfo.CurrentCulture);
            }

            // 环形裁剪：X 与各通道 Y 一并对齐到上限
            if (_xs.Count > MaxPoints)
            {
                int excess = _xs.Count - MaxPoints;
                _xs.RemoveRange(0, excess);
                foreach (List<double> series in _series)
                {
                    if (series.Count >= excess)
                    {
                        series.RemoveRange(0, excess);
                    }
                }
            }
        }

        string sampleRate = snap.SampleRateHz is { } rate && rate > 0
            ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} Hz", rate)
            : Placeholder;

        // 把绑定属性赋值和事件触发一次性 marshal 回 UI 线程；CurveInvalidated 事件
        // 里 View 会立刻同步读 CurveX/GetCurveValues，那两次读会再取 _curveLock 快照，
        // 与后台 Poll 的下一个 tick 互不阻塞。
        MarshalToUi(() =>
        {
            for (int i = 0; i < newTexts.Length; i++)
            {
                if (newTexts[i] is { } text)
                {
                    Channels[i].ValueText = text;
                }
            }

            SampleRateText = sampleRate;
            CurveInvalidated?.Invoke(this, EventArgs.Empty);
        });
    }

    /// <summary>把 action 调度到 UI 线程；已 Dispose 或无 Application 时静默丢弃。</summary>
    private void MarshalToUi(Action action)
    {
        if (_disposed) return;
        // C2A4.UI 工程同时开了 UseWPF 与 UseWindowsForms，裸 Application 会歧义；显式选 WPF 那个。
        var dispatcher = System.Windows.Application.Current?.Dispatcher;
        if (dispatcher is null) return;

        if (dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.BeginInvoke(action);
        }
    }

    /// <summary>清空曲线累积数据（重新开窗/复位用）。</summary>
    public void ClearCurve()
    {
        lock (_curveLock)
        {
            _xs.Clear();
            foreach (List<double> series in _series)
            {
                series.Clear();
            }

            _sampleCursor = 0;
            _lastStamp = default;
        }

        CurveInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private static string Tr(string key) => LanguageManager.Instance[key];

    /// <summary>释放：停定时器 → 等在飞 Poll 结束 → 放门闸（外壳窗口关闭时调用）。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Stop();

        // 阶段 1 A2：Poll 已后台化，Dispose 需等待在飞的那次跑完再回收 SemaphoreSlim，
        // 否则可能出现"ObjectDisposedException in PollOnceAsync"；超时兜底 500ms（远超单轮 Poll 耗时）。
        try
        {
            if (!_pollGate.Wait(TimeSpan.FromMilliseconds(500)))
            {
                // 超时：可能有极慢 Poll 卡在 collector 侧；放弃等待，后续 Poll 因 _disposed=true 会自行退出
            }
        }
        catch (ObjectDisposedException)
        {
            // 竞态：Wait 期间已被并发 Dispose；忽略
        }

        _pollGate.Dispose();
    }
}

/// <summary>
/// C2A4 单通道卡片项：通道 Id / 标题 / 颜色 / 实时值文本 / 显隐开关。
/// </summary>
public sealed class C2A4ChannelItem : ReactiveObject
{
    private string _valueText = "--";
    private bool _isVisible = true;

    public C2A4ChannelItem(int index, string channelId, string title, string colorHex)
    {
        Index = index;
        ChannelId = channelId;
        Title = title;
        ColorHex = colorHex;
    }

    /// <summary>通道索引（曲线数组下标）</summary>
    public int Index { get; }

    /// <summary>通道 Id（曲线唯一键）</summary>
    public string ChannelId { get; }

    /// <summary>本地化通道标题</summary>
    public string Title { get; }

    /// <summary>固定曲线颜色（十六进制）</summary>
    public string ColorHex { get; }

    /// <summary>实时值文本</summary>
    public string ValueText
    {
        get => _valueText;
        set => this.RaiseAndSetIfChanged(ref _valueText, value);
    }

    /// <summary>曲线是否可见（右侧开关绑定）</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set => this.RaiseAndSetIfChanged(ref _isVisible, value);
    }
}
