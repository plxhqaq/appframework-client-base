using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.InsulationResistance.UI.ViewModels;

/// <summary>共享仪器调试卡片；所有逻辑命令与自动化测试共用仪器串行闸。</summary>
public sealed class InsulationResistanceDebugPanelViewModel : ViewModelBase, IDeviceDebugStationPanel
{
    private static readonly TimeSpan GateWaitTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CommandCooldown = TimeSpan.FromSeconds(2);
    private readonly InsulationResistanceContext _context;
    private readonly InstrumentCommandCoordinator _coordinator;
    private readonly Queue<string> _responseLines = new();
    private string _lastSignature = string.Empty;
    private bool _isStationTesting;
    private bool _isBusy;
    private string _instrumentNameText = string.Empty;
    private bool _isConnected;
    private string _commandText = string.Empty;
    private string _responseText = string.Empty;
    private InsulationResistanceEngineKind? _preparedEngineKind;

    public InsulationResistanceDebugPanelViewModel(InsulationResistanceContext context, InstrumentCommandCoordinator coordinator)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _coordinator = coordinator ?? throw new ArgumentNullException(nameof(coordinator));
        SendCommand = ReactiveCommand.CreateFromTask(() => RunAsync(CommandText, false));
        QueryCommand = ReactiveCommand.CreateFromTask(() => RunAsync(CommandText, true));
        PreparedCommandInvoked = ReactiveCommand.CreateFromTask(
            (InsulationResistanceDebugCommand command) => RunAsync(command.Command, command.Query));
        RefreshTexts();
    }

    public string StationName => _context.StationName;
    public int StationNumber => _context.StationNumber;
    public ObservableCollection<InsulationResistanceDebugCommand> PreparedCommands { get; } = [];
    public ReactiveCommand<RxVoid, RxVoid> SendCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> QueryCommand { get; }
    public ReactiveCommand<InsulationResistanceDebugCommand, RxVoid> PreparedCommandInvoked { get; }
    public bool IsTh2690 => _context.ResolveRunSettings().EngineKind == InsulationResistanceEngineKind.Th2690;
    public string SafetyStatus => _context.Engine is not { } engine
        ? LanguageManager.Instance["RT_SafetyNotRequired"]
        : IsTh2690
            ? LanguageManager.Instance["RT_Th2690ProtocolLocked"]
            : !engine.RequiresSafetyFixtureFor(_context.ResolveRunSettings())
                ? LanguageManager.Instance["RT_SafetyNotRequired"]
                : engine.IsSafetyFixtureConfiguredFor(_context.ResolveRunSettings())
                    ? LanguageManager.Instance["RT_SafetyFixtureConfigured"]
                    : LanguageManager.Instance["RT_SafetyFixtureMissing"];

    public void RefreshRealtime()
    {
        RefreshPreparedCommands();
        IInstrumentDevice? instrument = _context.ResolveInstrument();
        string signature = instrument is null ? "none" : $"{instrument.Name}|{instrument.State}";
        if (signature != _lastSignature)
        {
            _lastSignature = signature;
            InstrumentNameText = instrument?.Name ?? NotConnectedText();
            IsConnected = instrument?.State == HardwareConnectionState.Connected;
        }
        bool testing = _context.IsTesting;
        if (testing != _isStationTesting)
        {
            _isStationTesting = testing;
            this.RaisePropertyChanged(nameof(CanSendCommands));
            this.RaisePropertyChanged(nameof(CanEditFreeCommand));
        }
    }
    public void RefreshTexts()
    {
        RefreshPreparedCommands();
        IInstrumentDevice? instrument = _context.ResolveInstrument();
        _lastSignature = instrument is null ? "none" : $"{instrument.Name}|{instrument.State}";
        InstrumentNameText = instrument?.Name ?? NotConnectedText();
        IsConnected = instrument?.State == HardwareConnectionState.Connected;
        this.RaisePropertyChanged(nameof(SafetyStatus));
    }
    public Task InitializeAsync()
    {
        RefreshRealtime();
        return Task.CompletedTask;
    }

    public string InstrumentNameText
    {
        get => _instrumentNameText;
        private set => this.RaiseAndSetIfChanged(ref _instrumentNameText, value);
    }
    public bool IsConnected
    {
        get => _isConnected;
        private set => this.RaiseAndSetIfChanged(ref _isConnected, value);
    }
    public bool CanSendCommands => !_isStationTesting && !_isBusy;
    public bool CanEditFreeCommand => CanSendCommands && !IsTh2690;
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            this.RaisePropertyChanged(nameof(CanSendCommands));
            this.RaisePropertyChanged(nameof(CanEditFreeCommand));
        }
    }
    public string CommandText
    {
        get => _commandText;
        set => this.RaiseAndSetIfChanged(ref _commandText, value);
    }
    public string ResponseText
    {
        get => _responseText;
        private set => this.RaiseAndSetIfChanged(ref _responseText, value);
    }

    private void RefreshPreparedCommands()
    {
        InsulationResistanceProfileSection profile = _context.ResolveRunSettings();
        if (_preparedEngineKind == profile.EngineKind) return;
        _preparedEngineKind = profile.EngineKind;
        PreparedCommands.Clear();
        foreach (InsulationResistanceDebugCommand command in _context.Engine?.GetDebugCommandsFor(profile) ?? [])
            PreparedCommands.Add(command);
        this.RaisePropertyChanged(nameof(PreparedCommands));
        this.RaisePropertyChanged(nameof(IsTh2690));
        this.RaisePropertyChanged(nameof(CanEditFreeCommand));
        this.RaisePropertyChanged(nameof(SafetyStatus));
    }

    private async Task RunAsync(string command, bool query)
    {
        string text = command?.Trim() ?? string.Empty;
        if (text.Length == 0 || !CanSendCommands) return;
        InsulationResistanceProfileSection profile = _context.ResolveRunSettings();
        if (IsTh2690 && _context.Engine?.GetDebugCommandsFor(profile).Any(candidate =>
                string.Equals(candidate.Command, text, StringComparison.OrdinalIgnoreCase) && candidate.Query == query) != true)
        {
            AppendResponse(LanguageManager.Instance["RT_Err_Th2690DebugCommandNotAllowed"]);
            return;
        }
        IsBusy = true;
        try
        {
            IInstrumentDevice? instrument = _context.ResolveInstrument();
            if (instrument is null || instrument.State != HardwareConnectionState.Connected)
            {
                InstrumentNameText = instrument?.Name ?? NotConnectedText();
                IsConnected = false;
                AppendResponse(NotConnectedText());
                return;
            }
            AppendResponse($"> {text}");
            await _coordinator.ExecuteAsync(instrument, async operationToken =>
            {
                using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(operationToken);
                cts.CancelAfter(CommandTimeout);
                InstrumentCommandAdapter adapter = new(instrument);
                if (query)
                    AppendResponse($"< {await adapter.QueryAsync(text, CommandTimeout, cts.Token)}");
                else
                {
                    await adapter.SendAsync(text, cts.Token).WaitAsync(CommandTimeout, cts.Token);
                    AppendResponse("< OK");
                }
                return true;
            }, CancellationToken.None, GateWaitTimeout).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AppendResponse($"! {ex.Message}");
            AppLogger.Warn($"[{StationName}] 仪器调试命令失败：{ex.Message}",
                _context.ModuleId, category: LogCategory.Device);
        }
        finally
        {
            await Task.Delay(CommandCooldown);
            IsBusy = false;
        }
    }

    private string NotConnectedText() => string.Format(
        LanguageManager.Instance.TryGet("IR_Err_InstrumentNotConnected") ?? "仪器未连接：{0}",
        _context.InstrumentName.Length > 0 ? _context.InstrumentName : StationName);

    private void AppendResponse(string line)
    {
        _responseLines.Enqueue(line);
        while (_responseLines.Count > 200) _responseLines.Dequeue();
        ResponseText = string.Join(Environment.NewLine, _responseLines);
    }
}
