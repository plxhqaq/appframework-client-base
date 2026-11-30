using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.Instrument.TH2690.UI.ViewModels;

/// <summary>TH2690 只读诊断页。仅提供白名单查询和受控安全停止，不提供自由命令输入。</summary>
public sealed class Th2690DiagnosticsViewModel : ViewModelBase, IDisposable
{
    private readonly IHardwareDevice _device;
    private readonly IInstrumentDevice _instrument;
    private readonly InstrumentCommandCoordinator _coordinator;
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly CancellationToken _disposeToken;
    private readonly object _disposeLock = new();
    private string _identityText = string.Empty;
    private string _sourceFunctionText = string.Empty;
    private string _ammeterFunctionText = string.Empty;
    private string _autoReturnText = string.Empty;
    private string _operationMessage = string.Empty;
    private bool _busy;
    private bool _disposed;

    public Th2690DiagnosticsViewModel(
        IHardwareDevice device,
        IInstrumentDevice instrument,
        InstrumentCommandCoordinator coordinator)
    {
        _device = device ?? throw new ArgumentNullException(nameof(device));
        _instrument = instrument ?? throw new ArgumentNullException(nameof(instrument));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        _disposeToken = _disposeCts.Token;

        IObservable<bool> canExecute = this.WhenAnyValue(x => x.CanOperate);
        QueryIdentityCommand = ReactiveCommand.CreateFromTask(QueryIdentityAsync, canExecute);
        QuerySourceFunctionCommand = ReactiveCommand.CreateFromTask(QuerySourceFunctionAsync, canExecute);
        QueryAmmeterFunctionCommand = ReactiveCommand.CreateFromTask(QueryAmmeterFunctionAsync, canExecute);
        QueryAutoReturnCommand = ReactiveCommand.CreateFromTask(QueryAutoReturnAsync, canExecute);
        QueryAllCommand = ReactiveCommand.CreateFromTask(QueryAllAsync, canExecute);
        SafetyStopCommand = ReactiveCommand.CreateFromTask(SafetyStopAsync, canExecute);
        ClearTrafficCommand = ReactiveCommand.Create(ClearTraffic);

        _device.StateChanged += OnStateChanged;
        _device.LogAppended += OnLogAppended;
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
    }

    public string DeviceName => _device.Name;

    public string DiagnosticsTitle => LanguageManager.Instance["HSW_Th2690DiagnosticsTitle"];

    public string WarningText => LanguageManager.Instance["HSW_Th2690SafetyWarning"];

    public string ProtocolWarningText => LanguageManager.Instance["HSW_Th2690ProtocolUnconfirmed"];

    public string ConnectionStateLabel => LanguageManager.Instance["HSW_Th2690ConnectionState"];

    public string IdentityLabel => LanguageManager.Instance["HSW_Th2690Identity"];

    public string SourceFunctionLabel => LanguageManager.Instance["HSW_Th2690SourceFunction"];

    public string AmmeterFunctionLabel => LanguageManager.Instance["HSW_Th2690AmmeterFunction"];

    public string AutoReturnLabel => LanguageManager.Instance["HSW_Th2690AutoReturn"];

    public string QueryButtonText => LanguageManager.Instance["HSW_Th2690Query"];

    public string QueryAllButtonText => LanguageManager.Instance["HSW_Th2690QueryAll"];

    public string SafetyStopButtonText => LanguageManager.Instance["HSW_Th2690SafetyStop"];

    public string ClearTrafficButtonText => LanguageManager.Instance["HSW_Th2690ClearTraffic"];

    public string RawTrafficTitle => LanguageManager.Instance["HSW_Th2690RawTraffic"];

    public string StatusText => _device.State == HardwareConnectionState.Connected
        ? LanguageManager.Instance["HSW_Th2690Connected"]
        : LanguageManager.Instance["HSW_Th2690Disconnected"];

    public bool IsConnected => _device.State == HardwareConnectionState.Connected;

    public bool CanOperate => !_disposed && IsConnected && !IsBusy;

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
            this.RaisePropertyChanged(nameof(CanOperate));
        }
    }

    public string IdentityText
    {
        get => _identityText;
        private set => this.RaiseAndSetIfChanged(ref _identityText, value);
    }

    public string SourceFunctionText
    {
        get => _sourceFunctionText;
        private set => this.RaiseAndSetIfChanged(ref _sourceFunctionText, value);
    }

    public string AmmeterFunctionText
    {
        get => _ammeterFunctionText;
        private set => this.RaiseAndSetIfChanged(ref _ammeterFunctionText, value);
    }

    public string AutoReturnText
    {
        get => _autoReturnText;
        private set => this.RaiseAndSetIfChanged(ref _autoReturnText, value);
    }

    public string OperationMessage
    {
        get => _operationMessage;
        private set => this.RaiseAndSetIfChanged(ref _operationMessage, value);
    }

    public ObservableCollection<string> RawTraffic { get; } = [];

    public ReactiveCommand<RxVoid, RxVoid> QueryIdentityCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> QuerySourceFunctionCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> QueryAmmeterFunctionCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> QueryAutoReturnCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> QueryAllCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SafetyStopCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> ClearTrafficCommand { get; }

    private Task QueryIdentityAsync(CancellationToken cancellationToken)
        => ExecuteQueryAsync(Th2690Commands.IdentityQuery, value => IdentityText = value, cancellationToken);

    private Task QuerySourceFunctionAsync(CancellationToken cancellationToken)
        => ExecuteQueryAsync(Th2690Commands.SourceFunctionQuery, value => SourceFunctionText = value, cancellationToken);

    private Task QueryAmmeterFunctionAsync(CancellationToken cancellationToken)
        => ExecuteQueryAsync(Th2690Commands.AmmeterFunctionQuery, value => AmmeterFunctionText = value, cancellationToken);

    private Task QueryAutoReturnAsync(CancellationToken cancellationToken)
        => ExecuteQueryAsync(Th2690Commands.AutoReturnQuery, value => AutoReturnText = value, cancellationToken);

    private async Task ExecuteQueryAsync(
        string command,
        Action<string> update,
        CancellationToken cancellationToken)
    {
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
                    operationCts.Token)
                .ConfigureAwait(true);
            ExecuteOnUiThread(() =>
            {
                update(response.Trim());
                OperationMessage = $"{command}: {LanguageManager.Instance["HSW_Th2690QueryOk"]}";
            });
        }
        catch (OperationCanceledException) when (_disposeToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            ExecuteOnUiThread(() => OperationMessage = $"{command}: {ex.Message}");
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task QueryAllAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource? operationCts = BeginOperation(cancellationToken);
        if (operationCts is null)
        {
            return;
        }

        (string Command, Action<string> Update)[] queries =
        [
            (Th2690Commands.IdentityQuery, value => IdentityText = value),
            (Th2690Commands.SourceFunctionQuery, value => SourceFunctionText = value),
            (Th2690Commands.AmmeterFunctionQuery, value => AmmeterFunctionText = value),
            (Th2690Commands.AutoReturnQuery, value => AutoReturnText = value)
        ];

        try
        {
            foreach ((string command, Action<string> update) in queries)
            {
                try
                {
                    string response = await _coordinator.ExecuteAsync(
                            _instrument,
                            token => _instrument.QueryAsync(command, token),
                            operationCts.Token)
                        .ConfigureAwait(true);
                    ExecuteOnUiThread(() => update(response.Trim()));
                }
                catch (OperationCanceledException) when (_disposeToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    ExecuteOnUiThread(() => OperationMessage = $"{command}: {ex.Message}");
                }
            }

            ExecuteOnUiThread(() => OperationMessage = LanguageManager.Instance["HSW_Th2690QueryAllCompleted"]);
        }
        finally
        {
            EndOperation();
        }
    }

    private async Task SafetyStopAsync(CancellationToken cancellationToken)
    {
        using CancellationTokenSource? operationCts = BeginOperation(cancellationToken);
        if (operationCts is null)
        {
            return;
        }

        List<string> failures = [];
        bool cancelled = false;
        try
        {
            await _coordinator.ExecuteAsync(
                    _instrument,
                    async token =>
                    {
                        foreach (string command in Th2690Commands.SafetyStopSequence)
                        {
                            try
                            {
                                await _instrument.SendAsync(command, token).ConfigureAwait(true);
                            }
                            catch (OperationCanceledException) when (_disposeToken.IsCancellationRequested)
                            {
                                cancelled = true;
                                return;
                            }
                            catch (Exception ex)
                            {
                                failures.Add($"{command}: {ex.Message}");
                            }
                        }
                    },
                    operationCts.Token)
                .ConfigureAwait(true);

            if (cancelled)
            {
                return;
            }

            ExecuteOnUiThread(() => OperationMessage = failures.Count == 0
                ? LanguageManager.Instance["HSW_Th2690SafetyStopCompleted"]
                : $"{LanguageManager.Instance["HSW_Th2690SafetyStopFailed"]} {string.Join(" | ", failures)}");
        }
        finally
        {
            EndOperation();
        }
    }

    private CancellationTokenSource? BeginOperation(CancellationToken cancellationToken)
    {
        lock (_disposeLock)
        {
            if (_disposed || _busy || _device.State != HardwareConnectionState.Connected)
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

    private void EndOperation()
    {
        lock (_disposeLock)
        {
            IsBusy = false;
        }
    }

    private void ClearTraffic()
    {
        if (_disposed)
        {
            return;
        }

        ExecuteOnUiThread(RawTraffic.Clear);
    }

    private void OnLogAppended(object? sender, HardwareLogEntry entry)
    {
        if (_disposed
            || (!entry.Message.StartsWith("[TX]", StringComparison.Ordinal)
                && !entry.Message.StartsWith("[RX]", StringComparison.Ordinal)))
        {
            return;
        }

        ExecuteOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            RawTraffic.Add($"{entry.Timestamp:HH:mm:ss.fff} {entry.Message}");
            while (RawTraffic.Count > 500)
            {
                RawTraffic.RemoveAt(0);
            }
        });
    }

    private void OnStateChanged(object? sender, HardwareStateChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ExecuteOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            this.RaisePropertyChanged(nameof(StatusText));
            this.RaisePropertyChanged(nameof(IsConnected));
            this.RaisePropertyChanged(nameof(CanOperate));
        });
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        ExecuteOnUiThread(() =>
        {
            if (_disposed)
            {
                return;
            }

            this.RaisePropertyChanged(nameof(DiagnosticsTitle));
            this.RaisePropertyChanged(nameof(WarningText));
            this.RaisePropertyChanged(nameof(ProtocolWarningText));
            this.RaisePropertyChanged(nameof(ConnectionStateLabel));
            this.RaisePropertyChanged(nameof(IdentityLabel));
            this.RaisePropertyChanged(nameof(SourceFunctionLabel));
            this.RaisePropertyChanged(nameof(AmmeterFunctionLabel));
            this.RaisePropertyChanged(nameof(AutoReturnLabel));
            this.RaisePropertyChanged(nameof(QueryButtonText));
            this.RaisePropertyChanged(nameof(QueryAllButtonText));
            this.RaisePropertyChanged(nameof(SafetyStopButtonText));
            this.RaisePropertyChanged(nameof(ClearTrafficButtonText));
            this.RaisePropertyChanged(nameof(RawTrafficTitle));
            this.RaisePropertyChanged(nameof(StatusText));
        });
    }

    private static void ExecuteOnUiThread(Action action)
    {
        System.Windows.Application? application = System.Windows.Application.Current;
        if (application is null || application.Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        _ = application.Dispatcher.BeginInvoke(action);
    }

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
        ExecuteOnUiThread(() => this.RaisePropertyChanged(nameof(CanOperate)));
    }
}
