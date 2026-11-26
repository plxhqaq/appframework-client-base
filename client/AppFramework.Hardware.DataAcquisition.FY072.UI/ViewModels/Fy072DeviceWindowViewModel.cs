// ============================================================================
//  文件：Fy072DeviceWindowViewModel.cs
//  说明：FY072 采集盒自定义功能页内容 VM（移植 ForceDisplacementBoxTool 能力）。
//        - 力-位移实时波形：以编码器(位移)为 X、重量(力)为 Y，仅窗口打开时以 ~80ms
//          轮询采集器原始快照（未经换算直出值），按帧时间戳去重后累积成曲线（环形上限）。
//        - UDP 控制命令：重量清零 / 编码器清零 / 写上下限报警值（复用 Fy072UdpCollector）。
//        - Modbus-RTU 参数配置见 Fy072ModbusPanelViewModel（独立串口客户端）。
//        无采集器实例（设备未装配/未连接）时优雅降级：不建定时器，控件禁用并提示。
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.FY072.Plugins;
using AppFramework.Hardware.DataAcquisition.Plugins;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.DataAcquisition.FY072.UI.ViewModels;

/// <summary>
/// FY072 功能页内容 ViewModel（每设备一实例，随窗口打开创建、关闭释放）。
/// </summary>
public sealed class Fy072DeviceWindowViewModel : ViewModelBase, IDisposable
{
    /// <summary>波形累积点数上限（超出丢弃最旧点）</summary>
    private const int MaxPoints = 4000;

    /// <summary>原始快照轮询间隔（ms）</summary>
    private const int PollIntervalMs = 80;

    private readonly IHardwareDevice _device;
    private readonly Fy072UdpCollector? _collector;
    private readonly List<double> _xs = [];
    private readonly List<double> _ys = [];
    private readonly DispatcherTimer? _timer;
    private DateTimeOffset _lastStamp;
    private bool _disposed;

    private double[] _curveX = Array.Empty<double>();
    private double[] _curveY = Array.Empty<double>();
    private string _weightText = Placeholder;
    private string _encoderText = Placeholder;
    private string _sampleRateText = Placeholder;
    private string _statusMessage = string.Empty;
    private decimal _upperLimit;
    private decimal _lowerLimit;
    private string _rawHex = string.Empty;
    private string _udpStateText = string.Empty;

    /// <summary>收发日志保留上限（环形，超出丢弃最旧，避免长时间开窗无界增长）</summary>
    private const int MaxLogLines = 300;

    private const string Placeholder = "--";

    /// <summary>曲线数据更新（View 代码后置订阅后拉取 <see cref="CurveX"/>/<see cref="CurveY"/> 重绘）。</summary>
    public event EventHandler? CurveInvalidated;

    /// <param name="device">目标 FY072 采集器设备</param>
    /// <param name="collectorManager">采集器管理器（按名取 Fy072UdpCollector 实例）</param>
    public Fy072DeviceWindowViewModel(IHardwareDevice device, IDataCollectorManager collectorManager)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        ArgumentNullException.ThrowIfNull(collectorManager);
        _collector = collectorManager.GetCollector<Fy072UdpCollector>(device.Name);

        WeightZeroCommand = ReactiveCommand.CreateFromTask(SendWeightZeroAsync);
        EncoderZeroCommand = ReactiveCommand.CreateFromTask(SendEncoderZeroAsync);
        WriteLimitsCommand = ReactiveCommand.CreateFromTask(WriteLimitsAsync);
        ClearCurveCommand = ReactiveCommand.Create(ClearCurve);
        ClearUdpLogCommand = ReactiveCommand.Create(ClearUdpLog);
        SendRawCommand = ReactiveCommand.CreateFromTask(SendRawAsync);

        Modbus = new Fy072ModbusPanelViewModel();

        if (_collector is not null)
        {
            _collector.Log += OnCollectorLog;
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PollIntervalMs) };
            _timer.Tick += (_, _) => Poll();
            _timer.Start();
        }
        else
        {
            StatusMessage = Tr("DH_Fy072_NoCollector");
        }
    }

    /// <summary>设备实例名（页头显示）</summary>
    public string DeviceName => _device.Name;

    /// <summary>是否取到采集器实例（false 时波形/控制区禁用）</summary>
    public bool HasCollector => _collector is not null;

    /// <summary>Modbus-RTU 参数配置子面板</summary>
    public Fy072ModbusPanelViewModel Modbus { get; }

    /// <summary>当前曲线 X 数组（编码器/位移）</summary>
    public double[] CurveX => _curveX;

    /// <summary>当前曲线 Y 数组（重量/力）</summary>
    public double[] CurveY => _curveY;

    /// <summary>最新重量原始值文本</summary>
    public string WeightText
    {
        get => _weightText;
        private set => this.RaiseAndSetIfChanged(ref _weightText, value);
    }

    /// <summary>最新编码器原始值文本</summary>
    public string EncoderText
    {
        get => _encoderText;
        private set => this.RaiseAndSetIfChanged(ref _encoderText, value);
    }

    /// <summary>采样率文本</summary>
    public string SampleRateText
    {
        get => _sampleRateText;
        private set => this.RaiseAndSetIfChanged(ref _sampleRateText, value);
    }

    /// <summary>状态/提示消息（本地化键或结果文本）</summary>
    public string StatusMessage
    {
        get => _statusMessage;
        private set => this.RaiseAndSetIfChanged(ref _statusMessage, value);
    }

    /// <summary>上限报警值（数值编辑器绑定）</summary>
    public decimal UpperLimit
    {
        get => _upperLimit;
        set => this.RaiseAndSetIfChanged(ref _upperLimit, value);
    }

    /// <summary>下限报警值（数值编辑器绑定）</summary>
    public decimal LowerLimit
    {
        get => _lowerLimit;
        set => this.RaiseAndSetIfChanged(ref _lowerLimit, value);
    }

    /// <summary>重量清零</summary>
    public ReactiveCommand<RxVoid, RxVoid> WeightZeroCommand { get; }

    /// <summary>编码器清零</summary>
    public ReactiveCommand<RxVoid, RxVoid> EncoderZeroCommand { get; }

    /// <summary>写上下限报警值</summary>
    public ReactiveCommand<RxVoid, RxVoid> WriteLimitsCommand { get; }

    /// <summary>清空波形</summary>
    public ReactiveCommand<RxVoid, RxVoid> ClearCurveCommand { get; }

    /// <summary>UDP 收发日志行（环形，View 绑定 ItemsControl/ListBox）</summary>
    public ObservableCollection<string> UdpLog { get; } = [];

    /// <summary>原始发送十六进制（空格分隔）</summary>
    public string RawHex
    {
        get => _rawHex;
        set => this.RaiseAndSetIfChanged(ref _rawHex, value);
    }

    /// <summary>网口状态文本（本地监听端点 + 连接态，只读展示）</summary>
    public string UdpStateText
    {
        get => _udpStateText;
        private set => this.RaiseAndSetIfChanged(ref _udpStateText, value);
    }

    /// <summary>清空 UDP 收发日志</summary>
    public ReactiveCommand<RxVoid, RxVoid> ClearUdpLogCommand { get; }

    /// <summary>发送原始十六进制帧到设备（调试用）</summary>
    public ReactiveCommand<RxVoid, RxVoid> SendRawCommand { get; }

    private void Poll()
    {
        UdpStateText = BuildUdpStateText();
        RawChannelSnapshot? snap = _collector?.ReadRawSnapshot();
        if (snap is null || snap.Timestamp == _lastStamp)
        {
            return;
        }

        _lastStamp = snap.Timestamp;

        double encoder = 0;
        double weight = 0;
        foreach (RawChannelValue channel in snap.Channels)
        {
            switch (channel.ChannelId)
            {
                case Fy072Channels.Encoder:
                    encoder = channel.RawValue;
                    break;
                case Fy072Channels.Weight:
                    weight = channel.RawValue;
                    break;
            }
        }

        _xs.Add(encoder);
        _ys.Add(weight);
        if (_xs.Count > MaxPoints)
        {
            int excess = _xs.Count - MaxPoints;
            _xs.RemoveRange(0, excess);
            _ys.RemoveRange(0, excess);
        }

        _curveX = _xs.ToArray();
        _curveY = _ys.ToArray();

        WeightText = weight.ToString("0.###", CultureInfo.CurrentCulture);
        EncoderText = encoder.ToString("0.###", CultureInfo.CurrentCulture);
        SampleRateText = snap.SampleRateHz is { } rate && rate > 0
            ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} Hz", rate)
            : Placeholder;

        CurveInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private void ClearCurve()
    {
        _xs.Clear();
        _ys.Clear();
        _curveX = Array.Empty<double>();
        _curveY = Array.Empty<double>();
        _lastStamp = default;
        CurveInvalidated?.Invoke(this, EventArgs.Empty);
    }

    private async Task SendWeightZeroAsync()
    {
        if (_collector is null)
        {
            return;
        }

        await RunCommandAsync(() => _collector.SendWeightZeroAsync(), "DH_Fy072_ZeroDone").ConfigureAwait(false);
    }

    private async Task SendEncoderZeroAsync()
    {
        if (_collector is null)
        {
            return;
        }

        await RunCommandAsync(() => _collector.SendEncoderZeroAsync(), "DH_Fy072_EncoderZeroDone").ConfigureAwait(false);
    }

    private async Task WriteLimitsAsync()
    {
        if (_collector is null)
        {
            return;
        }

        // 数值编辑器保证为数字，无需再解析/校验（限幅至 Int32 后下发）
        int upper = (int)UpperLimit;
        int lower = (int)LowerLimit;

        await RunCommandAsync(
            async () =>
            {
                await _collector.SendUpperLimitAsync(upper).ConfigureAwait(false);
                await _collector.SendLowerLimitAsync(lower).ConfigureAwait(false);
            },
            "DH_Fy072_LimitDone").ConfigureAwait(false);
    }

    private async Task RunCommandAsync(Func<Task> action, string successKey)
    {
        try
        {
            await action().ConfigureAwait(false);
            ExecuteOnUIThread(() => StatusMessage = Tr(successKey));
        }
        catch (Exception ex)
        {
            ExecuteOnUIThread(() => StatusMessage = ex.Message);
        }
    }

    private static string Tr(string key) => LanguageManager.Instance[key];

    /// <summary>采集器收发日志事件（可能来自后台线程）：封送到 UI 线程追加环形日志</summary>
    private void OnCollectorLog(object? sender, string message)
    {
        ExecuteOnUIThread(() =>
        {
            UdpLog.Add(message);
            int excess = UdpLog.Count - MaxLogLines;
            for (int i = 0; i < excess; i++)
            {
                UdpLog.RemoveAt(0);
            }
        });
    }

    private void ClearUdpLog() => UdpLog.Clear();

    private async Task SendRawAsync()
    {
        if (_collector is null)
        {
            return;
        }

        await RunCommandAsync(
            () =>
            {
                _collector.SendRawHex(RawHex);
                return Task.CompletedTask;
            },
            "DH_Fy072_RawSent").ConfigureAwait(false);
    }

    /// <summary>组装网口状态文本：连接态 + 本地监听端点（未启动时提示）。</summary>
    private string BuildUdpStateText()
    {
        Fy072UdpCollector? collector = _collector;
        if (collector is null)
        {
            return Tr("DH_Fy072_NoCollector");
        }

        string endpoint = collector.LocalEndPoint?.ToString() ?? "(未监听)";
        return $"{collector.State} · {endpoint}";
    }

    /// <summary>释放：停定时器并释放 Modbus 面板（外壳窗口关闭时调用）。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Stop();
        if (_collector is not null)
        {
            _collector.Log -= OnCollectorLog;
        }
        Modbus.Dispose();
    }
}
