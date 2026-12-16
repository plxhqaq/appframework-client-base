using System.Collections.ObjectModel;
using System.Windows;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.UI.Controls;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.Instrument.UI;

/// <summary>
/// 仪表设备功能页统一 ViewModel 基类：通用自由命令收发控制台、原始报文、
/// 连接状态与指令集目录（按当前指令集/语言生成），供各仪表页继承。
/// </summary>
public abstract class InstrumentFunctionViewModel : ViewModelBase, IDisposable
{
    private const int MaxRawTrafficLines = 500;

    private readonly IHardwareDevice _device;
    private readonly IInstrumentDevice _instrument;
    private readonly InstrumentCommandCoordinator _coordinator;
    private readonly Func<bool, IReadOnlyList<InstrumentCatalogNode>> _catalogFactory;
    private readonly string? _warningKey;
    private readonly InstrumentCommandSet _commandSet;
    private readonly bool _isScpi;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _disposeToken;
    private readonly object _disposeLock = new();
    private CancellationTokenSource? _copyFeedbackCts;
    private IReadOnlyList<InstrumentCatalogNode> _commandCatalog = [];
    private string _commandText = "*IDN?";
    private string _responseText = string.Empty;
    private string _copyFeedbackText = string.Empty;
    private bool _isCatalogExpanded = true;
    private bool _busy;
    private bool _disposed;

    protected InstrumentFunctionViewModel(
        IHardwareDevice device,
        IInstrumentDevice instrument,
        InstrumentCommandCoordinator coordinator,
        Func<bool, IReadOnlyList<InstrumentCatalogNode>> catalogFactory,
        string? warningKey = null)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _instrument = instrument ?? throw new ArgumentNullException(nameof(instrument));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _catalogFactory = catalogFactory ?? throw new ArgumentNullException(nameof(catalogFactory));
        _warningKey = warningKey;
        _disposeToken = _disposeCts.Token;
        _commandSet = device is IInstrumentCommandSetProvider provider
            ? provider.CommandSet
            : InstrumentCommandSet.Scpi;
        _isScpi = _commandSet == InstrumentCommandSet.Scpi;
        if (_isScpi)
        {
            _commandCatalog = _catalogFactory(IsEnglishCulture);
        }

        IObservable<bool> canExecute = this.WhenAnyValue(
            x => x.CanEditCommand,
            x => x.CommandText,
            (canEdit, command) => canEdit && !string.IsNullOrWhiteSpace(command));
        QueryCommand = ReactiveCommand.CreateFromTask(QueryAsync, canExecute);
        SendCommand = ReactiveCommand.CreateFromTask(SendAsync, canExecute);
        ClearCommand = ReactiveCommand.Create(Clear);
        ClearTrafficCommand = ReactiveCommand.Create(ClearTraffic);
        CopyCommand = ReactiveCommand.Create<string>(CopyCommandText);
        ExpandAllCommand = ReactiveCommand.Create(() => SetCatalogExpanded(true));
        CollapseAllCommand = ReactiveCommand.Create(() => SetCatalogExpanded(false));

        _device.StateChanged += OnDeviceStateChanged;
        _device.LogAppended += OnDeviceLogAppended;
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    protected IHardwareDevice Device => _device;

    protected IInstrumentDevice Instrument => _instrument;

    protected InstrumentCommandCoordinator Coordinator => _coordinator;

    protected CancellationToken DisposeToken => _disposeToken;

    protected bool IsDisposed => _disposed;

    protected bool IsScpiCommandSet => _isScpi;

    public string DeviceName => _device.Name;

    public virtual string StatusText => _device.State == HardwareConnectionState.Connected
        ? LanguageManager.Instance["DWF_Th9110_Connected"]
        : LanguageManager.Instance["DWF_Th9110_Disconnected"];

    public string WarningText => string.IsNullOrEmpty(_warningKey)
        ? string.Empty
        : LanguageManager.Instance[_warningKey];

    public string ProtocolNoticeText => _commandSet == InstrumentCommandSet.Modbus
        ? LanguageManager.Instance["DWF_Instrument_ModbusUnsupported"]
        : string.Empty;

    public string CatalogUnavailableText => ProtocolNoticeText;

    public bool IsConnected => _device.State == HardwareConnectionState.Connected;

    public bool IsCatalogAvailable => _isScpi;

    public string CatalogSummary
    {
        get
        {
            if (!_isScpi)
            {
                return string.Empty;
            }

            int count = InstrumentCatalog.CountCommands(_commandCatalog);
            return string.Format(
                LanguageManager.Instance["DWF_Instrument_CatalogSummary"],
                count,
                "SCPI");
        }
    }

    public IReadOnlyList<InstrumentCatalogNode> CommandCatalog
    {
        get => _commandCatalog;
        private set
        {
            this.RaiseAndSetIfChanged(ref _commandCatalog, value);
            this.RaisePropertyChanged(nameof(CatalogSummary));
        }
    }

    public bool IsCatalogExpanded
    {
        get => _isCatalogExpanded;
        set => this.RaiseAndSetIfChanged(ref _isCatalogExpanded, value);
    }

    public string CopyFeedbackText
    {
        get => _copyFeedbackText;
        private set => this.RaiseAndSetIfChanged(ref _copyFeedbackText, value);
    }

    public bool IsBusy
    {
        get => _busy;
        private set
        {
            if (_busy == value)
            {
                return;
            }

            _busy = value;
            RunOnUiThread(() =>
            {
                if (_disposed)
                {
                    return;
                }

                this.RaisePropertyChanged(nameof(IsBusy));
                this.RaisePropertyChanged(nameof(CanEditCommand));
                this.RaisePropertyChanged(nameof(CanOperate));
            });
        }
    }

    public bool CanEditCommand => !_disposed && IsConnected && !IsBusy && _isScpi;

    public bool CanOperate => CanEditCommand;

    public string CommandText
    {
        get => _commandText;
        set => this.RaiseAndSetIfChanged(ref _commandText, value ?? string.Empty);
    }

    public string ResponseText
    {
        get => _responseText;
        private set => this.RaiseAndSetIfChanged(ref _responseText, value);
    }

    public ObservableCollection<string> History { get; } = [];

    public ObservableCollection<string> RawTraffic { get; } = [];

    public ReactiveCommand<RxVoid, RxVoid> QueryCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SendCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ClearCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ClearTrafficCommand { get; }

    public ReactiveCommand<string, RxVoid> CopyCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ExpandAllCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> CollapseAllCommand { get; }

    protected static void RunOnUiThread(Action action)
    {
        Application? application = Application.Current;
        if (application is null || application.Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _ = application.Dispatcher.BeginInvoke(action);
    }

    protected CancellationTokenSource? BeginOperation(CancellationToken cancellationToken)
    {
        lock (_disposeLock)
        {
            if (_disposed || _busy || !IsConnected || !_isScpi)
            {
                return null;
            }

            CancellationTokenSource operationCts = CancellationTokenSource.CreateLinkedTokenSource(
                _disposeToken,
                cancellationToken);
            IsBusy = true;
            return operationCts;
        }
    }

    protected void EndOperation()
    {
        lock (_disposeLock)
        {
            IsBusy = false;
        }
    }

    protected void SetResponse(string response)
    {
        RunOnUiThread(() =>
        {
            if (!_disposed)
            {
                ResponseText = response;
            }
        });
    }

    protected virtual void OnConnectionStateChanged()
    {
    }

    protected virtual void OnLanguageChanged()
    {
    }

    protected virtual void OnDisposed()
    {
    }

    private async Task QueryAsync(CancellationToken cancellationToken)
    {
        string command = CommandText.Trim();
        using CancellationTokenSource? operationCts = BeginOperation(cancellationToken);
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
        using CancellationTokenSource? operationCts = BeginOperation(cancellationToken);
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

    private void Append(string command, string response)
    {
        RunOnUiThread(() =>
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

        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            History.Clear();
            ResponseText = string.Empty;
        });
    }

    private void ClearTraffic()
    {
        if (_disposed)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            if (!_disposed)
            {
                RawTraffic.Clear();
            }
        });
    }

    private void CopyCommandText(string command)
    {
        if (_disposed || string.IsNullOrWhiteSpace(command))
        {
            return;
        }

        try
        {
            Clipboard.SetText(command);
            CopyFeedbackText = string.Format(
                LanguageManager.Instance["DWF_Instrument_Copied"],
                command);
        }
        catch (Exception ex)
        {
            CopyFeedbackText = string.Format(
                LanguageManager.Instance["DWF_Instrument_CopyFailed"],
                ex.Message);
        }

        StartCopyFeedbackTimer();
    }

    private void StartCopyFeedbackTimer()
    {
        lock (_disposeLock)
        {
            _copyFeedbackCts?.Cancel();
            _copyFeedbackCts?.Dispose();
            _copyFeedbackCts = _disposed ? null : new CancellationTokenSource();
            if (_copyFeedbackCts is null)
            {
                return;
            }

            CancellationToken token = _copyFeedbackCts.Token;
            _ = HideCopyFeedbackAsync(token);
        }
    }

    private async Task HideCopyFeedbackAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(2200, token).ConfigureAwait(false);
            RunOnUiThread(() =>
            {
                if (!token.IsCancellationRequested && !_disposed)
                {
                    CopyFeedbackText = string.Empty;
                }
            });
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SetCatalogExpanded(bool expanded)
    {
        foreach (InstrumentCatalogNode node in _commandCatalog)
        {
            SetNodeExpanded(node, expanded);
        }
    }

    private static void SetNodeExpanded(InstrumentCatalogNode node, bool expanded)
    {
        node.IsExpanded = expanded;
        if (node is InstrumentCatalogGroup group)
        {
            foreach (InstrumentCatalogNode child in group.Children)
            {
                SetNodeExpanded(child, expanded);
            }
        }
    }

    private void OnDeviceStateChanged(object? sender, HardwareStateChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(IsConnected));
            this.RaisePropertyChanged(nameof(CanEditCommand));
            this.RaisePropertyChanged(nameof(CanOperate));
            OnConnectionStateChanged();
        });
    }

    private void OnDeviceLogAppended(object? sender, HardwareLogEntry entry)
    {
        if (_disposed
            || (!entry.Message.StartsWith("[TX]", StringComparison.Ordinal)
                && !entry.Message.StartsWith("[RX]", StringComparison.Ordinal)))
        {
            return;
        }

        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            RawTraffic.Add($"{entry.Timestamp:HH:mm:ss.fff} {entry.Message}");
            while (RawTraffic.Count > MaxRawTrafficLines)
            {
                RawTraffic.RemoveAt(0);
            }
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        RunOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (_isScpi)
            {
                CommandCatalog = _catalogFactory(IsEnglishCulture);
            }

            CopyFeedbackText = string.Empty;
            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(WarningText));
            this.RaisePropertyChanged(nameof(ProtocolNoticeText));
            this.RaisePropertyChanged(nameof(CatalogUnavailableText));
            this.RaisePropertyChanged(nameof(CatalogSummary));
            OnLanguageChanged();
        });
    }

    private static bool IsEnglishCulture =>
        LanguageManager.CurrentCulture.Name.StartsWith("en", StringComparison.OrdinalIgnoreCase);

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
            _copyFeedbackCts?.Cancel();
            _copyFeedbackCts?.Dispose();
            _copyFeedbackCts = null;
        }

        _device.StateChanged -= OnDeviceStateChanged;
        _device.LogAppended -= OnDeviceLogAppended;
        LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
        OnDisposed();
        RunOnUiThread(() =>
        {
            this.RaisePropertyChanged(nameof(CanEditCommand));
            this.RaisePropertyChanged(nameof(CanOperate));
        });
    }
}
