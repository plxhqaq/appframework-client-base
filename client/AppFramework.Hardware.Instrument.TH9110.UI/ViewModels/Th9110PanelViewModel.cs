// ============================================================================
//  文件：Th9110PanelViewModel.cs
//  说明：TH9110 功能页（仪器参数查询）内容 VM。经 IInstrumentDevice 逐条查询
//        仪表内部参数（仪器标识/触发方式/自动返回/显示页面/直流耐压步进参数/
//        绝缘电阻步进参数），配「刷新」按钮手动触发，只读展示最近一次返回值。
//        设备未连接时刷新按钮禁用；连接状态事件可能任意线程触发 → 切回 UI 线程。
//        命令族依据：TH9110 使用说明书 VER1.6 第 5 章（指令文本统一取 Th9110Commands）。
// ============================================================================

using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.Instrument.TH9110.UI.ViewModels;

/// <summary>
/// TH9110 功能页内容 ViewModel（每设备一实例，随窗口打开创建、关闭释放）。
/// </summary>
public sealed class Th9110PanelViewModel : ViewModelBase, IDisposable
{
    private const string Placeholder = "--";

    private readonly IHardwareDevice _device;
    private readonly IInstrumentDevice _instrument;
    private readonly CancellationTokenSource _disposeCts = new();
    private bool _disposed;
    private bool _isRefreshing;

    /// <param name="device">目标仪器设备（通用面，供名称/状态显示）</param>
    /// <param name="instrument">仪器命令交互面（查询用）</param>
    public Th9110PanelViewModel(IHardwareDevice device, IInstrumentDevice instrument)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _instrument = instrument ?? throw new ArgumentNullException(nameof(instrument));

        // 查询清单（顺序即显示顺序；步进号取 1，指令文本见 Th9110Commands，现场改拼写只动那个表）
        (string LabelKey, string Command)[] queries =
        [
            ("DWF_Th9110_Param_Identity", Th9110Commands.Identity),
            ("DWF_Th9110_Param_TriggerMode", Th9110Commands.TriggerModeQuery),
            ("DWF_Th9110_Param_AutoFetch", Th9110Commands.AutoFetchQuery),
            ("DWF_Th9110_Param_DisplayPage", Th9110Commands.DisplayPageQuery),
            ("DWF_Th9110_Param_DcVoltage", Th9110Commands.DcVoltageQuery),
            ("DWF_Th9110_Param_DcCurrentUpper", Th9110Commands.DcCurrentUpperLimitQuery),
            ("DWF_Th9110_Param_DcTestTime", Th9110Commands.DcTestTimeQuery),
            ("DWF_Th9110_Param_IrVoltage", Th9110Commands.IrVoltageQuery),
            ("DWF_Th9110_Param_IrResistanceLower", Th9110Commands.IrResistanceLowerLimitQuery),
            ("DWF_Th9110_Param_IrTestTime", Th9110Commands.IrTestTimeQuery),
        ];
        foreach ((string labelKey, string command) in queries)
        {
            Rows.Add(new Th9110QueryRowViewModel(labelKey, command));
        }

        RefreshCommand = ReactiveCommand.CreateFromTask(RefreshAsync);

        _device.StateChanged += OnStateChanged;
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    /// <summary>设备实例名（页头显示）</summary>
    public string DeviceName => _device.Name;

    /// <summary>连接状态文本（已连接/未连接）</summary>
    public string StatusText => _device.State == HardwareConnectionState.Connected
        ? LanguageManager.Instance["DWF_Th9110_Connected"]
        : LanguageManager.Instance["DWF_Th9110_Disconnected"];

    /// <summary>是否已连接（刷新按钮可用条件）</summary>
    public bool IsConnected => _device.State == HardwareConnectionState.Connected;

    /// <summary>是否刷新中</summary>
    public bool IsRefreshing
    {
        get => _isRefreshing;
        private set => this.RaiseAndSetIfChanged(ref _isRefreshing, value);
    }

    /// <summary>参数查询行清单（固定顺序）</summary>
    public ObservableCollection<Th9110QueryRowViewModel> Rows { get; } = [];

    /// <summary>刷新：逐条查询全部参数（串行执行，避免传输层命令队列竞争）</summary>
    public ReactiveCommand<RxVoid, RxVoid> RefreshCommand { get; }

    private async Task RefreshAsync()
    {
        if (_device.State != HardwareConnectionState.Connected)
        {
            return;
        }

        // 重复点击时取消上一轮未完成的查询（结果行保留旧值，逐条覆盖）
        using CancellationTokenSource cts =
            CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
        IsRefreshing = true;
        try
        {
            string failedText = LanguageManager.Instance["DWF_Th9110_QueryFailed"];
            foreach (Th9110QueryRowViewModel row in Rows)
            {
                cts.Token.ThrowIfCancellationRequested();
                try
                {
                    string response = await _instrument.QueryAsync(row.Command, cts.Token);
                    row.SetValue(string.IsNullOrWhiteSpace(response) ? Placeholder : response.Trim());
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception)
                {
                    row.SetValue(failedText);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // 窗口关闭或刷新重入取消：保留当前显示
        }
        finally
        {
            IsRefreshing = false;
        }
    }

    private void OnStateChanged(object? sender, HardwareStateChangedEventArgs e)
    {
        // 状态事件可能任意线程触发，切回 UI 线程刷新绑定
        ExecuteOnUIThread(() =>
        {
            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(IsConnected));
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        // 参数名跟随语言切换（命令与值不变）
        foreach (Th9110QueryRowViewModel row in Rows)
        {
            row.RefreshLabel();
        }

        this.RaisePropertyChanged(nameof(StatusText));
    }

    /// <summary>释放：取消进行中的查询并退订事件（外壳窗口关闭时调用）。</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _disposeCts.Cancel();
        _disposeCts.Dispose();
        _device.StateChanged -= OnStateChanged;
        LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
    }
}

/// <summary>单条参数查询行（本地化参数名 + 查询指令 + 最近一次返回值）。</summary>
public sealed class Th9110QueryRowViewModel : ViewModelBase
{
    private readonly string _labelKey;
    private string _label;
    private string _valueText = "--";

    public Th9110QueryRowViewModel(string labelKey, string command)
    {
        _labelKey = labelKey;
        Command = command;
        _label = LanguageManager.Instance[labelKey];
    }

    /// <summary>参数名（已本地化）</summary>
    public string Label
    {
        get => _label;
        private set => this.RaiseAndSetIfChanged(ref _label, value);
    }

    /// <summary>查询指令（只读展示）</summary>
    public string Command { get; }

    /// <summary>最近一次返回值文本（未查询/失败时为占位）</summary>
    public string ValueText
    {
        get => _valueText;
        private set => this.RaiseAndSetIfChanged(ref _valueText, value);
    }

    public void SetValue(string text) => ValueText = text;

    public void RefreshLabel() => Label = LanguageManager.Instance[_labelKey];
}
