using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.States;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor;

public sealed class RightWiperContext : IStationRuntime
{
    public const string ModuleIdValue = "RightWiperMotor";

    private readonly IBoardCommunicationClient _board;
    private RightWiperStationSection _stationSection;
    private IPlcClient _plcClient;
    private IPlcAddressTable? _addressTable;
    private string? _pendingBarcode;
    private IPreemptiveClaimSource? _preemptiveClaimSource;
    private bool _preemptiveScanSignaled;

    public RightWiperContext(
        int stationNumber,
        string stationName,
        string profileName,
        IPlcClient plcClient,
        IBoardCommunicationClient board,
        RightWiperStationSection? stationSection = null)
    {
        StationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName;
        _plcClient = plcClient ?? throw new ArgumentNullException(nameof(plcClient));
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _stationSection = stationSection ?? new RightWiperStationSection();
        Addresses = RightWiperPlcAddresses.CreateForStation(stationNumber);
        StateMachine = StateMachineBuilder.Create(stationName)
            .AddState(new WaitState(this))
            .AddState(new RunningState(this))
            .AddState(new CompletedState(this))
            .AddTransition("Wait.Start", RightWiperStates.Wait, RightWiperStates.Running, RightWiperEvents.Start, _ => !string.IsNullOrWhiteSpace(SerialNumber))
            .AddTransition("Running.Completed", RightWiperStates.Running, RightWiperStates.Completed, RightWiperEvents.Completed)
            .AddTransition("Completed.Reset", RightWiperStates.Completed, RightWiperStates.Wait, RightWiperEvents.Reset)
            .Build();
    }

    public string ModuleId => ModuleIdValue;

    public string StationName { get; }

    public int StationNumber { get; }

    public string ProfileName { get; set; }

    public TestProfile? Profile { get; set; }

    public object? ModuleProfileSection => Profile?.ModuleSection;

    public RightWiperProfileSection? ProfileSection => Profile?.ModuleSection as RightWiperProfileSection;

    public RightWiperStationSection StationSection
    {
        get => _stationSection;
        set => _stationSection = value ?? throw new ArgumentNullException(nameof(value));
    }

    public RightWiperPlcAddresses Addresses { get; }

    public IPlcAddressTable? AddressTable
    {
        get => _addressTable;
        set
        {
            if (value is null)
            {
                return;
            }

            _addressTable = value;
            _plcClient = new PlcAccessGuard(_plcClient, value);
        }
    }

    public IPlcClient PlcClient => _plcClient;

    public IStateMachine StateMachine { get; }

    public bool IsIdle => StateMachine.Status == MachineStatus.Running
                          && StateMachine.CurrentState == RightWiperStates.Wait;

    public bool IsTesting => StateMachine.CurrentState == RightWiperStates.Running;

    public string StationCode => SerialNumber;

    public string CurrentStateDisplayName => StateMachine.CurrentState switch
    {
        RightWiperStates.Wait => "待机",
        RightWiperStates.Running => "测试中",
        RightWiperStates.Completed => "已完成",
        _ => StateMachine.CurrentState,
    };

    public GraphExecutionResult? CurrentResult { get; private set; }

    public bool HandlesResultPersistence => true;

    public RightWiperTestSnapshot? CurrentSnapshot { get; private set; }

    public string? ErrorMessage
    {
        get => _errorMessage;
        set
        {
            _errorMessage = value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                ErrorReported?.Invoke(this, new StationErrorEventArgs(StationName, StationNumber, value, requiresUnlock: true));
            }
        }
    }

    private string? _errorMessage;

    public DateTime? TestStartedAt { get; private set; }

    public DateTime? TestFinishedAt { get; private set; }

    public string SerialNumber
    {
        get => _serialNumber;
        private set
        {
            if (_serialNumber == value)
            {
                return;
            }

            _serialNumber = value;
            SerialNumberChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private string _serialNumber = string.Empty;

    public int ScanTimeoutMs { get; set; }

    public Func<RightWiperTestSnapshot, Task>? ResultCompletedHandler { get; set; }

    public event EventHandler? ResultUpdated;

    public event EventHandler? SerialNumberChanged;

    public event EventHandler<StationErrorEventArgs>? ErrorReported;

    public RuntimePhase GetPhase(string stateName) => stateName switch
    {
        RightWiperStates.Wait => RuntimePhase.Idle,
        RightWiperStates.Running => RuntimePhase.RunForward,
        RightWiperStates.Completed => RuntimePhase.Completed,
        _ => RuntimePhase.Other,
    };

    public Task OnStationStartedAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public async Task PollIdleAsync(CancellationToken cancellationToken = default)
    {
        if (!IsIdle)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(_pendingBarcode))
        {
            SerialNumber = _pendingBarcode.Trim();
            _pendingBarcode = null;
            await StateMachine.TriggerEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (_preemptiveClaimSource is null || !_plcClient.IsConnected)
        {
            return;
        }

        ushort start = await _plcClient.ReadAsync<ushort>(Addresses.Start, cancellationToken).ConfigureAwait(false);
        if (start != 1 || !_preemptiveScanSignaled)
        {
            return;
        }

        _preemptiveScanSignaled = false;
        string? claimed = await _preemptiveClaimSource.ClaimAsync().ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(claimed))
        {
            SerialNumber = claimed.Trim();
            await StateMachine.TriggerEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StartFromIdleAsync(CancellationToken cancellationToken = default)
    {
        if (!IsIdle)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(SerialNumber) && !string.IsNullOrWhiteSpace(_pendingBarcode))
        {
            SerialNumber = _pendingBarcode.Trim();
        }

        if (!string.IsNullOrWhiteSpace(SerialNumber))
        {
            await StateMachine.TriggerEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(barcode);
        string normalized = barcode.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();
        if (IsIdle)
        {
            SerialNumber = normalized;
            await StateMachine.TriggerEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            _pendingBarcode = normalized;
        }
    }

    public Task ClearSerialNumberAndResetAsync(CancellationToken cancellationToken = default)
    {
        _pendingBarcode = null;
        if (!IsTesting)
        {
            SerialNumber = string.Empty;
        }

        return Task.CompletedTask;
    }

    public void SetPendingBarcode(string barcode)
        => _pendingBarcode = string.IsNullOrWhiteSpace(barcode) ? null : barcode.Trim();

    public Task SignalPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        _preemptiveScanSignaled = true;
        return Task.CompletedTask;
    }

    public Task ClearPreemptiveScanAsync(CancellationToken cancellationToken = default)
    {
        _preemptiveScanSignaled = false;
        _pendingBarcode = null;
        return Task.CompletedTask;
    }

    public void AttachPreemptiveClaimSource(IPreemptiveClaimSource? source)
        => _preemptiveClaimSource = source;

    public bool IsScanAwaitingState(string stateName)
        => stateName == RightWiperStates.Wait;

    public Task NotifyScanCheckTimeoutAsync(CancellationToken cancellationToken = default)
    {
        if (IsIdle)
        {
            _pendingBarcode = null;
            SerialNumber = string.Empty;
        }

        return Task.CompletedTask;
    }

    public IReadOnlyList<LiveCurveSnapshot> GetLiveCurves() => [];

    public Task PushRunParametersAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    public void RebindCollector(StationCollectorBinding binding)
    {
    }

    public void RebindPlc(IPlcClient plc, int stationNumber)
    {
        _plcClient = _addressTable is null
            ? plc ?? throw new ArgumentNullException(nameof(plc))
            : new PlcAccessGuard(plc ?? throw new ArgumentNullException(nameof(plc)), _addressTable);
    }

    internal void BeginTest()
    {
        ErrorMessage = null;
        TestStartedAt = DateTime.Now;
        TestFinishedAt = null;
    }

    internal void CompleteTest(RightWiperTestSnapshot snapshot)
    {
        CurrentSnapshot = snapshot;
        if (ProfileSection is { } profile)
        {
            CurrentResult = RightWiperResultProjection.ToExecutionResult(snapshot, profile);
        }

        TestFinishedAt = snapshot.FinishedAt;
        ErrorMessage = snapshot.Error;
        ResultUpdated?.Invoke(this, EventArgs.Empty);
    }

    internal void ResetForWait()
    {
        _pendingBarcode = null;
        _preemptiveScanSignaled = false;
        SerialNumber = string.Empty;
        ErrorMessage = null;
    }

    internal RightWiperTestEngine CreateEngine()
    {
        RightWiperProfileSection profile = ProfileSection
            ?? throw new InvalidOperationException("工位未绑定右边刷测试档案");
        return new RightWiperTestEngine(
            _plcClient,
            _board,
            profile,
            _stationSection,
            Addresses,
            StationNumber,
            StationName,
            ProfileName);
    }

    internal Task FireEventAsync(string eventName, CancellationToken cancellationToken = default)
        => StateMachine.TriggerEventAsync(eventName, cancellationToken);
}
