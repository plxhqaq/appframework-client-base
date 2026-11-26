// ============================================================================
//  文件：Keithley2602ConsoleViewModel.cs
//  说明：Keithley 2602 自由命令控制台（查询/下发/响应与命令历史）。
//        设备未连接或命令执行中禁用输入和命令按钮；关闭窗口时取消在途命令，
//        并退订设备状态与语言切换事件。命令历史只记录实际下达的指令文本。
// ============================================================================

using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.Instrument.Keithley2602.UI.ViewModels;

/// <summary>Keithley 2602 自由命令控制台（每设备一实例，随窗口打开创建、关闭释放）。</summary>
public sealed class Keithley2602ConsoleViewModel : ViewModelBase, IDisposable
{
    private readonly IHardwareDevice _device;
    private readonly IInstrumentDevice _instrument;
    private readonly InstrumentCommandCoordinator _coordinator;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _disposeToken;
    private readonly object _disposeLock = new();
    private string _commandText = "*IDN?";
    private string _responseText = string.Empty;
    private bool _busy;
    private bool _disposed;

    /// <param name="device">目标仪器设备（通用面，供名称/状态显示）</param>
    /// <param name="instrument">仪器命令交互面（查询/下发用）</param>
    /// <param name="coordinator">与自动化测试共享的硬件层逻辑命令协调器</param>
    public Keithley2602ConsoleViewModel(
        IHardwareDevice device,
        IInstrumentDevice instrument,
        InstrumentCommandCoordinator coordinator)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _instrument = instrument ?? throw new ArgumentNullException(nameof(instrument));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _disposeToken = _disposeCts.Token;

        IObservable<bool> canExecute = this.WhenAnyValue(
            x => x.CanEditCommand, x => x.CommandText,
            (canEdit, command) => canEdit && !string.IsNullOrWhiteSpace(command));
        QueryCommand = ReactiveCommand.CreateFromTask(QueryAsync, canExecute);
        SendCommand = ReactiveCommand.CreateFromTask(SendAsync, canExecute);
        ClearCommand = ReactiveCommand.Create(Clear);

        _device.StateChanged += OnStateChanged;
        _device.LogAppended += OnLogAppended;
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    /// <summary>设备实例名（页头显示）</summary>
    public string DeviceName => _device.Name;

    /// <summary>Keithley 源表安全提示：软件关闭输出不能替代硬件联锁与放电。</summary>
    public string WarningText => LanguageManager.Instance["DWF_KeithleySafetyWarning"];

    /// <summary>连接状态文本（已连接/未连接）</summary>
    public string StatusText => _device.State == HardwareConnectionState.Connected
        ? LanguageManager.Instance["DWF_Th9110_Connected"]
        : LanguageManager.Instance["DWF_Th9110_Disconnected"];

    /// <summary>是否已连接（命令按钮可用条件之一）</summary>
    public bool IsConnected => _device.State == HardwareConnectionState.Connected;

    /// <summary>命令输入与操作可用（已连接、未忙碌且窗口未释放）</summary>
    public bool CanEditCommand => !_disposed && IsConnected && !IsBusy;

    /// <summary>是否正在查询或下发</summary>
    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (_busy == value)
            {
                return;
            }

            this.RaiseAndSetIfChanged(ref _busy, value);
            this.RaisePropertyChanged(nameof(CanEditCommand));
        }
    }

    /// <summary>自由输入命令（查询/发送共用）</summary>
    public string CommandText
    {
        get => _commandText;
        set => this.RaiseAndSetIfChanged(ref _commandText, value ?? string.Empty);
    }

    /// <summary>最近一次查询响应、下发确认或错误文本</summary>
    public string ResponseText
    {
        get => _responseText;
        private set => this.RaiseAndSetIfChanged(ref _responseText, value);
    }

    /// <summary>已下达命令历史（不含显示前缀）</summary>
    public ObservableCollection<string> History { get; } = [];

    /// <summary>驱动记录的原始 TX/RX 字节（最多保留 500 条）。</summary>
    public ObservableCollection<string> RawTraffic { get; } = [];

    /// <summary>查询自由命令（发送并等待一条响应）</summary>
    public ReactiveCommand<RxVoid, RxVoid> QueryCommand { get; }

    /// <summary>下发自由命令（不等待响应）</summary>
    public ReactiveCommand<RxVoid, RxVoid> SendCommand { get; }

    /// <summary>清空命令历史与最近响应</summary>
    public ReactiveCommand<RxVoid, RxVoid> ClearCommand { get; }

    private async Task QueryAsync(CancellationToken cancellationToken)
    {
        string command = CommandText.Trim();
        using CancellationTokenSource? operationCts = BeginOperation(command, cancellationToken);
        if (operationCts is null)
        {
            return;
        }

        try
        {
            string response = await _coordinator.ExecuteAsync(
                _instrument,
                token => _instrument.QueryAsync(command, token),
                operationCts.Token).ConfigureAwait(false);
            Append(command, response.Trim());
        }
        catch (OperationCanceledException) when (_disposeToken.IsCancellationRequested)
        {
            // 窗口关闭：静默取消，不把取消写入响应区。
        }
        catch (Exception ex)
        {
            Append(command, ex.Message);
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task SendAsync(CancellationToken cancellationToken)
    {
        string command = CommandText.Trim();
        using CancellationTokenSource? operationCts = BeginOperation(command, cancellationToken);
        if (operationCts is null)
        {
            return;
        }

        try
        {
            await _coordinator.ExecuteAsync(
                _instrument,
                token => _instrument.SendAsync(command, token),
                operationCts.Token).ConfigureAwait(false);
            Append(command, LanguageManager.Instance["HIP_Dbg_SentOk"]);
        }
        catch (OperationCanceledException) when (_disposeToken.IsCancellationRequested)
        {
            // 窗口关闭：静默取消，不把取消写入响应区。
        }
        catch (Exception ex)
        {
            Append(command, ex.Message);
        }
        finally
        {
            EndOperation();
        }
    }

    /// <summary>
    /// 在释放锁内完成忙碌门禁与关联令牌创建，避免 Dispose 与新建在途操作竞态。
    /// </summary>
    private CancellationTokenSource? BeginOperation(string command, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(command) || _device.State != HardwareConnectionState.Connected)
        {
            return null;
        }

        lock (_disposeLock)
        {
            if (_disposed || _busy)
            {
                return null;
            }

            CancellationTokenSource operationCts = CancellationTokenSource.CreateLinkedTokenSource(
                _disposeToken, cancellationToken);
            IsBusy = true;
            return operationCts;
        }
    }

    private void EndOperation()
    {
        lock (_disposeLock)
        {
            IsBusy = false;
        }
    }

    private void Append(string command, string response)
    {
        ExecuteOnUIThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            History.Add(command);
            ResponseText = response;
        });
    }

    private void Clear()
    {
        if (_disposed)
        {
            return;
        }

        History.Clear();
        ResponseText = string.Empty;
    }

    private void OnLogAppended(object? sender, HardwareLogEntry entry)
    {
        if (_disposed || (!entry.Message.StartsWith("[TX]", StringComparison.Ordinal)
            && !entry.Message.StartsWith("[RX]", StringComparison.Ordinal)))
        {
            return;
        }

        ExecuteOnUIThread(() =>
        {
            if (_disposed) return;
            RawTraffic.Add($"{entry.Timestamp:HH:mm:ss.fff} {entry.Message}");
            while (RawTraffic.Count > 500) RawTraffic.RemoveAt(0);
        });
    }

    private void OnStateChanged(object? sender, HardwareStateChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ExecuteOnUIThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(IsConnected));
            this.RaisePropertyChanged(nameof(CanEditCommand));
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ExecuteOnUIThread(() =>
        {
            if (!_disposed)
            {
                this.RaisePropertyChanged(nameof(StatusText));
                this.RaisePropertyChanged(nameof(WarningText));
            }
        });
    }

    /// <summary>释放：取消在途查询/下发并退订事件（外壳窗口关闭时调用）。</summary>
    public void Dispose()
    {
        lock (_disposeLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }

        _device.StateChanged -= OnStateChanged;
        _device.LogAppended -= OnLogAppended;
        LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
        ExecuteOnUIThread(() => this.RaisePropertyChanged(nameof(CanEditCommand)));
    }
}
