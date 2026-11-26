// ============================================================================
//  文件：CollectorDeviceWindowViewModel.cs
//  说明：采集器通用功能页内容 VM。按设备 TypeId 找到采集器插件描述符的通道声明，
//        逐通道显示「原始直出值（未经换算）+ 采样率」。取数经 IRawCollectorSnapshotSource
//        （按 TypeId 匹配插件实现）；无实现或无数据时优雅降级显示 --。
//        仅窗口打开时以 1s 定时轮询（VM 随窗口创建、关闭由外壳 Dispose 停表）。
// ============================================================================

using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using ReactiveUI;

namespace AppFramework.Hardware.DataAcquisition.UI.ViewModels;

/// <summary>
/// 采集器功能页内容 ViewModel（每设备一实例，随窗口打开创建、关闭释放）。
/// </summary>
public sealed class CollectorDeviceWindowViewModel : ViewModelBase, IDisposable
{
    /// <summary>轮询间隔（仅窗口打开期间运行）</summary>
    private const int PollIntervalMs = 1000;

    private const string Placeholder = "--";

    private readonly IRawCollectorSnapshotSource? _rawSource;
    private readonly IHardwareDevice _device;
    private readonly DispatcherTimer? _timer;
    private bool _disposed;

    private string _sampleRateText = Placeholder;

    /// <param name="device">目标采集器设备</param>
    /// <param name="pluginDescriptors">采集器插件描述符集合（枚举通道声明）</param>
    /// <param name="rawSources">原始值快照源集合（按 TypeId 匹配取数）</param>
    public CollectorDeviceWindowViewModel(
        IHardwareDevice device,
        IEnumerable<ICollectorPluginDescriptor> pluginDescriptors,
        IEnumerable<IRawCollectorSnapshotSource> rawSources)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));

        ICollectorPluginDescriptor? plugin = pluginDescriptors?
            .FirstOrDefault(p => string.Equals(p.TypeId, device.TypeId, StringComparison.OrdinalIgnoreCase));
        _rawSource = rawSources?
            .FirstOrDefault(s => string.Equals(s.TypeId, device.TypeId, StringComparison.OrdinalIgnoreCase));

        if (plugin is not null)
        {
            foreach (ChannelDescriptor channel in plugin.Channels)
            {
                Channels.Add(new CollectorChannelRowViewModel(channel.Id, LanguageManager.Instance[channel.DisplayNameKey], channel.DefaultUnit));
            }
        }

        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;

        if (_rawSource is not null && Channels.Count > 0)
        {
            _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(PollIntervalMs) };
            _timer.Tick += (_, _) => Poll();
            _timer.Start();
            Poll();
        }
    }

    /// <summary>设备实例名（页头显示）</summary>
    public string DeviceName => _device.Name;

    /// <summary>是否具备原始值取数能力（无实现时页内显示提示而非空表）</summary>
    public bool HasRawSource => _rawSource is not null && Channels.Count > 0;

    /// <summary>通道行（固定，逐行显示原始值）</summary>
    public ObservableCollection<CollectorChannelRowViewModel> Channels { get; } = [];

    /// <summary>采样率文本（不可得时为 --）</summary>
    public string SampleRateText
    {
        get => _sampleRateText;
        private set => this.RaiseAndSetIfChanged(ref _sampleRateText, value);
    }

    private void Poll()
    {
        RawChannelSnapshot? snapshot = _rawSource?.Read(_device.Name);
        if (snapshot is null)
        {
            SampleRateText = Placeholder;
            foreach (CollectorChannelRowViewModel row in Channels)
            {
                row.SetRawValue(Placeholder);
            }

            return;
        }

        SampleRateText = snapshot.SampleRateHz is double rate
            ? string.Format(CultureInfo.CurrentCulture, "{0:0.#} Hz", rate)
            : Placeholder;

        foreach (CollectorChannelRowViewModel row in Channels)
        {
            RawChannelValue? value = snapshot.Channels
                .FirstOrDefault(c => string.Equals(c.ChannelId, row.ChannelId, StringComparison.OrdinalIgnoreCase));
            row.SetRawValue(value is null
                ? Placeholder
                : value.RawValue.ToString("0.####", CultureInfo.CurrentCulture));
        }
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // 通道显示名跟随语言切换（Id 不变，仅重取本地化标签）
        foreach (CollectorChannelRowViewModel row in Channels)
        {
            row.RefreshLabel();
        }

        this.RaisePropertyChanged(nameof(DeviceName));
    }

    /// <summary>释放：停止轮询定时器并退订语言事件（外壳窗口关闭时调用）。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _timer?.Stop();

        LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
    }
}

/// <summary>单个采集通道行（通道 Id + 本地化标签 + 原始值文本）。</summary>
public sealed class CollectorChannelRowViewModel : ViewModelBase
{
    /// <summary>无数据占位文本</summary>
    private const string NoDataPlaceholder = "--";

    private readonly string _displayNameKey;
    private readonly string? _unit;
    private string _label;
    private string _rawValueText = NoDataPlaceholder;

    public CollectorChannelRowViewModel(string channelId, string label, string? unit = null)
    {
        ChannelId = channelId;
        _displayNameKey = ResolveKey(channelId);
        _unit = unit;
        _label = label;
    }

    /// <summary>通道 Id</summary>
    public string ChannelId { get; }

    /// <summary>通道显示名（已本地化）</summary>
    public string Label
    {
        get => _label;
        private set => this.RaiseAndSetIfChanged(ref _label, value);
    }

    /// <summary>原始值文本（未换算；无数据显示 --）</summary>
    public string RawValueText
    {
        get => _rawValueText;
        private set => this.RaiseAndSetIfChanged(ref _rawValueText, value);
    }

    public void SetRawValue(string text)
    {
        // 有值且声明了默认单位时拼接后缀（原始直出页按插件默认单位呈现）；无数据占位不加单位
        RawValueText = text == NoDataPlaceholder || string.IsNullOrEmpty(_unit) ? text : $"{text} {_unit}";
    }

    public void RefreshLabel()
    {
        if (!string.IsNullOrEmpty(_displayNameKey))
        {
            Label = LanguageManager.Instance[_displayNameKey];
        }
    }

    // 通道 Id → 显示名资源键（复用硬件设置页既有键；无匹配则保留原标签）
    private static string ResolveKey(string channelId) => channelId switch
    {
        "Encoder" => "HSW_ChannelEncoder",
        "Weight" => "HSW_ChannelWeight",
        _ => string.Empty,
    };
}
