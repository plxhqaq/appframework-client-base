using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Instrument.TH2690;
using AppFramework.Hardware.Instrument.TH2690.UI.Catalogs;
using AppFramework.Hardware.Instrument.UI;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Hardware.Instrument.TH2690.UI.ViewModels;

/// <summary>TH2690 诊断页（统一仪表模板 + 白名单查询卡片与受控安全停止）。</summary>
public sealed class Th2690DiagnosticsViewModel : InstrumentFunctionViewModel
{
    private string _identityText = string.Empty;
    private string _sourceFunctionText = string.Empty;
    private string _ammeterFunctionText = string.Empty;
    private string _autoReturnText = string.Empty;
    private string _operationMessage = string.Empty;

    public Th2690DiagnosticsViewModel(
        IHardwareDevice device,
        IInstrumentDevice instrument,
        InstrumentCommandCoordinator coordinator)
        : base(device, instrument, coordinator, Th2690CommandCatalog.Build, "HSW_Th2690SafetyWarning")
    {
        IObservable<bool> canExecute = this.WhenAnyValue(x => x.CanOperate);
        QueryIdentityCommand = ReactiveCommand.CreateFromTask(QueryIdentityAsync, canExecute);
        QuerySourceFunctionCommand = ReactiveCommand.CreateFromTask(QuerySourceFunctionAsync, canExecute);
        QueryAmmeterFunctionCommand = ReactiveCommand.CreateFromTask(QueryAmmeterFunctionAsync, canExecute);
        QueryAutoReturnCommand = ReactiveCommand.CreateFromTask(QueryAutoReturnAsync, canExecute);
        QueryAllCommand = ReactiveCommand.CreateFromTask(QueryAllAsync, canExecute);
        SafetyStopCommand = ReactiveCommand.CreateFromTask(SafetyStopAsync, canExecute);
    }

    public override string StatusText => Device.State == HardwareConnectionState.Connected
        ? LanguageManager.Instance["HSW_Th2690Connected"]
        : LanguageManager.Instance["HSW_Th2690Disconnected"];

    public string DiagnosticsTitle => LanguageManager.Instance["HSW_Th2690DiagnosticsTitle"];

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

    public ReactiveCommand<RxVoid, RxVoid> QueryIdentityCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> QuerySourceFunctionCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> QueryAmmeterFunctionCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> QueryAutoReturnCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> QueryAllCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SafetyStopCommand { get; }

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
            string response = await Coordinator.ExecuteAsync(
                    Instrument,
                    token => Instrument.QueryAsync(command, token),
                    operationCts.Token)
                .ConfigureAwait(true);
            RunOnUiThread(() =>
            {
                if (IsDisposed)
                {
                    return;
                }

                update(response.Trim());
                OperationMessage = $"{command}: {LanguageManager.Instance["HSW_Th2690QueryOk"]}";
            });
        }
        catch (OperationCanceledException) when (DisposeToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            RunOnUiThread(() =>
            {
                if (!IsDisposed)
                {
                    OperationMessage = $"{command}: {ex.Message}";
                }
            });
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
                    string response = await Coordinator.ExecuteAsync(
                            Instrument,
                            token => Instrument.QueryAsync(command, token),
                            operationCts.Token)
                        .ConfigureAwait(true);
                    RunOnUiThread(() =>
                    {
                        if (!IsDisposed)
                        {
                            update(response.Trim());
                        }
                    });
                }
                catch (OperationCanceledException) when (DisposeToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    RunOnUiThread(() =>
                    {
                        if (!IsDisposed)
                        {
                            OperationMessage = $"{command}: {ex.Message}";
                        }
                    });
                }
            }

            RunOnUiThread(() =>
            {
                if (!IsDisposed)
                {
                    OperationMessage = LanguageManager.Instance["HSW_Th2690QueryAllCompleted"];
                }
            });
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
            await Coordinator.ExecuteAsync(
                    Instrument,
                    async token =>
                    {
                        foreach (string command in Th2690Commands.SafetyStopSequence)
                        {
                            try
                            {
                                await Instrument.SendAsync(command, token).ConfigureAwait(true);
                            }
                            catch (OperationCanceledException) when (DisposeToken.IsCancellationRequested)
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

            RunOnUiThread(() =>
            {
                if (!IsDisposed)
                {
                    OperationMessage = failures.Count == 0
                        ? LanguageManager.Instance["HSW_Th2690SafetyStopCompleted"]
                        : $"{LanguageManager.Instance["HSW_Th2690SafetyStopFailed"]} {string.Join(" | ", failures)}";
                }
            });
        }
        finally
        {
            EndOperation();
        }
    }

    protected override void OnLanguageChanged()
    {
        this.RaisePropertyChanged(nameof(DiagnosticsTitle));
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
    }
}
