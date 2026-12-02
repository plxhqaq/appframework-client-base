using AppFramework.Core.Internationalization;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Configuration;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.States;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Module.RightWiperMotor;

public sealed class RightWiperContext : IStationRuntime, IAndroidBoardBinding
{
    public const string ModuleIdValue = "RightWiperMotor";
    public const string VisionModuleIdValue = "RightWiperVision";

    private readonly string _moduleId;
    private readonly IBoardCommunicationClient _board;
    // 自动化测试、设备调试与同设备的通用 ADB 页共用主板命令闸；只抢闸、不排队。
    private readonly AndroidBoardCommandGate _boardGate;
    private int _debugBoardCommandActive;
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
        RightWiperStationSection? stationSection = null,
        AndroidBoardCommandGate? boardCommandGate = null,
        string? moduleId = null)
    {
        _moduleId = string.IsNullOrWhiteSpace(moduleId) ? ModuleIdValue : moduleId;
        StationNumber = stationNumber;
        StationName = stationName;
        ProfileName = profileName;
        _plcClient = plcClient ?? throw new ArgumentNullException(nameof(plcClient));
        _board = board ?? throw new ArgumentNullException(nameof(board));
        _boardGate = boardCommandGate ?? new AndroidBoardCommandGate();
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

    public string ModuleId => _moduleId;

    public string StationName { get; }

    public int StationNumber { get; }

    public string ProfileName { get; set; }

    public TestProfile? Profile { get; set; }

    public object? ModuleProfileSection => Profile?.ModuleSection;

    public IRightWiperProfileSection? ProfileSection => Profile?.ModuleSection as IRightWiperProfileSection;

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

    /// <summary>当前安卓板卡；未绑定时为空。</summary>
    public IAndroidBoardDevice? AndroidDevice
    {
        get => _androidDevice;
        set
        {
            if (ReferenceEquals(_androidDevice, value))
            {
                return;
            }

            _androidDevice = value;
            AndroidDeviceChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private IAndroidBoardDevice? _androidDevice;

    /// <summary>安卓板卡实例被热重载替换时触发（UI 需重挂状态订阅）。</summary>
    public event EventHandler? AndroidDeviceChanged;

    public IStateMachine StateMachine { get; }

    public bool IsIdle => StateMachine.Status == MachineStatus.Running
                          && StateMachine.CurrentState == RightWiperStates.Wait;

    public bool IsTesting => StateMachine.CurrentState == RightWiperStates.Running;

    /// <summary>调试或同设备通用 ADB 命令是否正占用主板（不含命令结束后的界面冷却）。</summary>
    public bool IsBoardBusy => Volatile.Read(ref _debugBoardCommandActive) != 0 || _boardGate.IsBusy;

    /// <summary>是否允许手动调试命令；测试与调试主板操作互斥且均不排队。</summary>
    public bool CanRunBoardDebug => !IsTesting && !IsBoardBusy;

    public string StationCode => SerialNumber;

    public string CurrentStateDisplayName => StateMachine.CurrentState switch
    {
        RightWiperStates.Wait => LanguageManager.Instance["RW_StateWait"],
        RightWiperStates.Running => LanguageManager.Instance["RW_StateRunning"],
        RightWiperStates.Completed => LanguageManager.Instance["RW_StateCompleted"],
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

    public event EventHandler<RightWiperProgressEventArgs>? ProgressReported;

    public event EventHandler<StationErrorEventArgs>? ErrorReported;

    public void ReportProgress(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        ProgressReported?.Invoke(this, new RightWiperProgressEventArgs(message, DateTime.Now));
    }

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

        bool hasPendingBarcode = !string.IsNullOrWhiteSpace(_pendingBarcode);
        bool hasPreemptiveScan = _preemptiveClaimSource is not null && _preemptiveScanSignaled;
        if ((!hasPendingBarcode && !hasPreemptiveScan) || !_plcClient.IsConnected)
        {
            return;
        }

        // 与老程序 StateStop/StateScan 一致：先收到 PLC 侧启动信号（Start=1），才消费已扫条码并开始测试。
        ushort start = await _plcClient.ReadAsync<ushort>(Addresses.Start, cancellationToken).ConfigureAwait(false);
        if (start != 1)
        {
            return;
        }

        if (hasPendingBarcode)
        {
            SerialNumber = _pendingBarcode!.Trim();
            _pendingBarcode = null;
            await StateMachine.TriggerEventAsync(RightWiperEvents.Start, cancellationToken).ConfigureAwait(false);
            return;
        }

        _preemptiveScanSignaled = false;
        string? claimed = await _preemptiveClaimSource!.ClaimAsync().ConfigureAwait(false);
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

    public Task SubmitSerialNumberAsync(string barcode, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(barcode);
        string normalized = barcode.Replace("\r", string.Empty).Replace("\n", string.Empty).Trim();

        // 扫码只挂起条码，不在空闲态直接开测：等 PLC 启动信号由 PollIdleAsync 消费（与老程序一致）。
        _pendingBarcode = normalized;
        if (IsIdle)
        {
            SerialNumber = normalized;
        }

        return Task.CompletedTask;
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

    /// <inheritdoc />
    public void RebindAndroidBoardDevice(IAndroidBoardDevice? device)
    {
        AndroidDevice = device;
        if (_board is AdbDjiBoardClient adbBoard)
        {
            adbBoard.Rebind(device);
        }
    }

    /// <summary>
    /// 手动调试主板操作的安全入口。零等待抢闸，测试中、已有调试命令或测试已抢闸时立即拒绝；
    /// 不向调用方暴露可变板卡引用，并与整个测试流程共用 <see cref="_boardGate"/>。
    /// </summary>
    public async Task<T> ExecuteBoardDebugAsync<T>(
        Func<IBoardCommunicationClient, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        cancellationToken.ThrowIfCancellationRequested();
        if (IsTesting || IsBoardBusy || !_boardGate.TryEnter())
        {
            throw new InvalidOperationException(LanguageManager.Instance["RW_Error_BoardBusyDebug"]);
        }

        try
        {
            // 抢闸后再次检查，堵住测试恰好在本方法检查之后进入 Running 的竞态。
            if (IsTesting)
            {
                throw new InvalidOperationException(LanguageManager.Instance["RW_Error_TestRunningDebug"]);
            }

            Volatile.Write(ref _debugBoardCommandActive, 1);
            return await operation(_board, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Volatile.Write(ref _debugBoardCommandActive, 0);
            _boardGate.Release();
        }
    }

    /// <summary>无返回值调试命令的安全重载。</summary>
    public Task ExecuteBoardDebugAsync(
        Func<IBoardCommunicationClient, CancellationToken, Task> operation,
        CancellationToken cancellationToken = default)
        => ExecuteBoardDebugAsync(async (board, token) =>
        {
            await operation(board, token).ConfigureAwait(false);
            return true;
        }, cancellationToken);

    internal async Task<RightWiperTestSnapshot> RunTestAsync(string serialNumber, CancellationToken cancellationToken)
    {
        // 不等待调试命令结束，避免测试排队后突然抢占；拒绝由状态机按测试失败收尾。
        cancellationToken.ThrowIfCancellationRequested();
        if (!_boardGate.TryEnter())
        {
            throw new InvalidOperationException(LanguageManager.Instance["RW_Error_BoardBusyTest"]);
        }

        try
        {
            return await CreateEngine().RunAsync(serialNumber, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _boardGate.Release();
        }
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
            CurrentResult = profile switch
            {
                RightWiperVisionProfileSection vision => RightWiperResultProjection.ToExecutionResult(snapshot, vision),
                RightWiperProfileSection height => RightWiperResultProjection.ToExecutionResult(snapshot, height),
                _ => null,
            };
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

    internal IRightWiperTestEngine CreateEngine()
    {
        IRightWiperProfileSection section = ProfileSection
            ?? throw new InvalidOperationException(LanguageManager.Instance["RW_Error_NoProfile"]);
        return section switch
        {
            RightWiperVisionProfileSection vision => new RightWiperVisionTestEngine(
                _plcClient,
                _board,
                vision,
                _stationSection,
                Addresses,
                StationNumber,
                StationName,
                ProfileName,
                progress: ReportProgress),
            RightWiperProfileSection height => new RightWiperTestEngine(
                _plcClient,
                _board,
                height,
                _stationSection,
                Addresses,
                StationNumber,
                StationName,
                ProfileName,
                progress: ReportProgress),
            _ => throw new InvalidOperationException(LanguageManager.Instance["RW_Error_NoProfile"]),
        };
    }

    internal Task FireEventAsync(string eventName, CancellationToken cancellationToken = default)
        => StateMachine.TriggerEventAsync(eventName, cancellationToken);
}
