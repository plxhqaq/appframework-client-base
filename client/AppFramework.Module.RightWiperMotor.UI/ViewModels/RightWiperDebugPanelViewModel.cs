using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Module;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.RightWiperMotor.UI.ViewModels;

/// <summary>
/// 右边刷设备调试卡片。PLC 由卡片自己的 1s 轻量定时器读取；
/// Android 读写只能由按钮触发，绝不接入宿主 200ms RefreshRealtime。
/// </summary>
public sealed class RightWiperDebugPanelViewModel : ViewModelBase, IDeviceDebugStationPanel, IDisposable
{
    private const int PlcRefreshIntervalMs = 1000;
    private const int MaxResponseLines = 200;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan CommandCooldown = TimeSpan.FromMilliseconds(800);

    private readonly RightWiperContext _context;
    private readonly AdbDjiRegister[] _androidRegisters;
    private readonly AdbDjiRegister _speedControlRegister;
    private readonly DispatcherTimer _plcTimer;
    private readonly ObservableAsPropertyHelper<bool> _canDebugOperate;
    private readonly object _lifetimeLock = new();
    private readonly Queue<string> _responseLines = new();
    private CancellationTokenSource _lifetimeCts = new();
    private CancellationTokenSource? _activeAndroidOperation;
    private int _activationVersion;
    private bool _isActive = true;
    private bool _disposed;
    private bool _isBusy;
    private bool _plcRefreshInFlight;
    private string _responseText = string.Empty;
    private string _lastPlcReadText = "--";
    private string _lastAndroidReadText = "--";
    private string _plcStateText = LanguageManager.Instance["RW_Debug_NotRead"];
    private string _androidStateText = LanguageManager.Instance["RW_Debug_NotConnected"];
    private int _voltageValue = 7500;

    public RightWiperDebugPanelViewModel(RightWiperContext context, IPermissionService permissionService)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        ArgumentNullException.ThrowIfNull(permissionService);
        bool isVision = context.ModuleId == RightWiperContext.VisionModuleIdValue;
        _speedControlRegister = isVision
            ? AdbDjiRegister.OutputTerminalRotationalSpeedControl
            : AdbDjiRegister.RotationalVoltageControl;
        _androidRegisters = isVision
            ?
            [
                AdbDjiRegister.RotatingMotorCurrent,
                AdbDjiRegister.OutputTerminalRotationalSpeed,
                AdbDjiRegister.OutputTerminalRotationalSpeedControl,
                AdbDjiRegister.PotentiometerVoltage,
                AdbDjiRegister.SteppingMotorSwingsOutCurrent,
                AdbDjiRegister.ProductLayoutControl,
                AdbDjiRegister.ZeroHallState,
            ]
            :
            [
                AdbDjiRegister.RotatingMotorCurrent,
                AdbDjiRegister.OutputTerminalRotationalSpeed,
                AdbDjiRegister.PotentiometerVoltage,
                AdbDjiRegister.SteppingMotorSwingsOutCurrent,
                AdbDjiRegister.ProductLayoutControl,
                AdbDjiRegister.RotationalVoltageControl,
            ];
        _canDebugOperate = permissionService.ObservePermission(PermissionType.DeviceDebugOperate)
            .ToProperty(this, x => x.CanDebugOperate);
        this.PropertyChanged += OnCanDebugOperateChanged;
        StationName = context.StationName;
        StationNumber = context.StationNumber;

        BuildPlcItems();
        BuildAndroidItems();

        IObservable<bool> canOperate = this.WhenAnyValue(x => x.CanOperate);
        ConnectAndroidCommand = ReactiveCommand.CreateFromTask(() => ExecuteAndroidAsync(
            T("RW_Debug_CmdConnectAndroid"), (board, token, version) => ConnectAndDescribeAsync(board, token, version)), canOperate);
        RefreshAndroidCommand = ReactiveCommand.CreateFromTask(RefreshAndroidAsync, canOperate);
        StopMotorCommand = ReactiveCommand.CreateFromTask(() => WriteAndroidAsync(
            T("RW_Debug_CmdStopMotor"), _speedControlRegister, 0), canOperate);
        SwingOutCommand = ReactiveCommand.CreateFromTask(() => WriteAndroidAsync(
            T("RW_Debug_CmdSwingOut"), AdbDjiRegister.ProductLayoutControl, 1), canOperate);
        SwingInCommand = ReactiveCommand.CreateFromTask(() => WriteAndroidAsync(
            T("RW_Debug_CmdSwingIn"), AdbDjiRegister.ProductLayoutControl, 0), canOperate);
        SetVoltageCommand = ReactiveCommand.CreateFromTask(() => WriteAndroidAsync(
            $"{T(isVision ? "RW_Debug_CmdSetSpeed" : "RW_Debug_CmdSetVoltage")} {VoltageValue}", _speedControlRegister, VoltageValue), canOperate);

        // 这是卡片私有 PLC 定时器，不是宿主实时刷新，也不会触发任何 Android 调用。
        _plcTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.CurrentDispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(PlcRefreshIntervalMs)
        };
        _plcTimer.Tick += OnPlcTimerTick;
        RefreshRealtime();
    }

    public string StationName { get; }

    public int StationNumber { get; }

    public ObservableCollection<DebugDataItemViewModel> PlcItems { get; } = [];

    public ObservableCollection<DebugDataItemViewModel> AndroidItems { get; } = [];

    public ReactiveCommand<RxVoid, RxVoid> ConnectAndroidCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> RefreshAndroidCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> StopMotorCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SwingOutCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SwingInCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> SetVoltageCommand { get; }

    /// <summary>旋转电机电压设定值（mV）。</summary>
    public int VoltageValue
    {
        get => _voltageValue;
        set => this.RaiseAndSetIfChanged(ref _voltageValue, value);
    }

    public string PlcStateText
    {
        get => _plcStateText;
        private set => this.RaiseAndSetIfChanged(ref _plcStateText, value);
    }

    public string AndroidStateText
    {
        get => _androidStateText;
        private set => this.RaiseAndSetIfChanged(ref _androidStateText, value);
    }

    public string LastPlcReadText
    {
        get => _lastPlcReadText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _lastPlcReadText, value);
            this.RaisePropertyChanged(nameof(LastPlcReadDisplayText));
        }
    }

    public string LastAndroidReadText
    {
        get => _lastAndroidReadText;
        private set
        {
            this.RaiseAndSetIfChanged(ref _lastAndroidReadText, value);
            this.RaisePropertyChanged(nameof(LastAndroidReadDisplayText));
        }
    }

    public string LastPlcReadDisplayText => string.Format(T("RW_Debug_LastRead"), _lastPlcReadText);

    public string LastAndroidReadDisplayText => string.Format(T("RW_Debug_LastRead"), _lastAndroidReadText);

    public string ResponseText
    {
        get => _responseText;
        private set => this.RaiseAndSetIfChanged(ref _responseText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            this.RaiseAndSetIfChanged(ref _isBusy, value);
            this.RaisePropertyChanged(nameof(CanOperate));
        }
    }

    /// <summary>宿主设备调试操作权限；只读实时刷新不受此权限限制。</summary>
    public bool CanDebugOperate => _canDebugOperate.Value;

    /// <summary>Android 手动操作；真正互斥由 Context 的主板闸和测试状态再次保证。</summary>
    public bool CanOperate => !_disposed && _isActive && CanDebugOperate
                              && !IsBusy && _context.CanRunBoardDebug;

    public string StationStateText => _context.CurrentStateDisplayName;

    #region 宿主契约

    public void RefreshRealtime()
    {
        if (_disposed || !_isActive) return;
        // 只更新本地状态与按钮可用性：严禁在这里读取或连接 Android。
        bool testing = _context.IsTesting;
        bool boardBusy = _context.IsBoardBusy;
        string signature = $"{testing}|{boardBusy}";
        if (signature != _lastStateSignature)
        {
            _lastStateSignature = signature;
            this.RaisePropertyChanged(nameof(CanOperate));
            this.RaisePropertyChanged(nameof(StationStateText));
        }

        PlcStateText = _context.PlcClient.IsConnected
            ? T("RW_Debug_Connected")
            : T("RW_Debug_NotConnected");
        AndroidStateText = _context.AndroidDevice?.State switch
        {
            HardwareConnectionState.Connected => T("RW_Debug_Connected"),
            HardwareConnectionState.Error => T("RW_Debug_DeviceError"),
            _ => T("RW_Debug_NotConnected")
        };
    }

    private string _lastStateSignature = string.Empty;

    public void RefreshTexts()
    {
        foreach (DebugDataItemViewModel item in PlcItems)
        {
            item.RaiseLabelChanged();
        }
        foreach (DebugDataItemViewModel item in AndroidItems)
        {
            item.RaiseLabelChanged();
        }
        this.RaisePropertyChanged(nameof(StationStateText));
        this.RaisePropertyChanged(nameof(LastPlcReadDisplayText));
        this.RaisePropertyChanged(nameof(LastAndroidReadDisplayText));
        RefreshRealtime();
    }

    public Task InitializeAsync()
    {
        // 首帧仅刷新状态，不进行 Android 读取。
        RefreshRealtime();
        return Task.CompletedTask;
    }

    #endregion

    #region PLC（卡片私有 1s 刷新）

    public void StartPlcRefresh()
    {
        lock (_lifetimeLock)
        {
            if (_disposed) return;
            if (!_isActive)
            {
                _isActive = true;
                _activationVersion++;
                // 旧令牌保持取消状态，确保旧激活的在途回调永远不会误写新页面。
                _lifetimeCts = new CancellationTokenSource();
            }
        }

        this.RaisePropertyChanged(nameof(CanOperate));
        _plcTimer.Start();
    }

    public void StopPlcRefresh()
    {
        _plcTimer.Stop();
        CancellationTokenSource lifetime;
        CancellationTokenSource? androidOperation;
        lock (_lifetimeLock)
        {
            if (_disposed || !_isActive) return;
            _isActive = false;
            _activationVersion++;
            lifetime = _lifetimeCts;
            androidOperation = _activeAndroidOperation;
        }

        lifetime.Cancel();
        androidOperation?.Cancel();
        IsBusy = false;
        this.RaisePropertyChanged(nameof(CanOperate));
    }

    public void Dispose()
    {
        CancellationTokenSource lifetime;
        CancellationTokenSource? androidOperation;
        lock (_lifetimeLock)
        {
            if (_disposed) return;
            _disposed = true;
            _isActive = false;
            _activationVersion++;
            lifetime = _lifetimeCts;
            androidOperation = _activeAndroidOperation;
        }

        _plcTimer.Stop();
        _plcTimer.Tick -= OnPlcTimerTick;
        this.PropertyChanged -= OnCanDebugOperateChanged;
        lifetime.Cancel();
        androidOperation?.Cancel();
        _canDebugOperate.Dispose();
        lifetime.Dispose();
        GC.SuppressFinalize(this);
    }

    private void OnCanDebugOperateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CanDebugOperate))
        {
            this.RaisePropertyChanged(nameof(CanOperate));
        }
    }

    private bool IsActivationCurrent(int version, CancellationToken lifetimeToken)
        => !_disposed && _isActive && version == _activationVersion && !lifetimeToken.IsCancellationRequested;

    private void EnsureActivation(int version, CancellationToken operationToken)
    {
        if (!IsActivationCurrent(version, operationToken))
        {
            throw new OperationCanceledException(operationToken);
        }
    }

    private void OnPlcTimerTick(object? sender, EventArgs e)
    {
        int version;
        CancellationToken lifetimeToken;
        lock (_lifetimeLock)
        {
            if (_disposed || !_isActive) return;
            version = _activationVersion;
            lifetimeToken = _lifetimeCts.Token;
        }

        _ = ObservePlcRefreshAsync(version, lifetimeToken);
    }

    private async Task ObservePlcRefreshAsync(int version, CancellationToken lifetimeToken)
    {
        try
        {
            await RefreshPlcAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppendResponseForActivation(
                string.Format(T("RW_Debug_PlcTimerError"), ex.Message),
                version,
                lifetimeToken);
        }
    }

    private async Task RefreshPlcAsync()
    {
        int version;
        CancellationToken lifetimeToken;
        lock (_lifetimeLock)
        {
            if (_disposed || !_isActive) return;
            version = _activationVersion;
            lifetimeToken = _lifetimeCts.Token;
        }

        if (_plcRefreshInFlight || IsBusy || _context.IsTesting || _context.IsBoardBusy)
        {
            return;
        }

        if (!_context.PlcClient.IsConnected)
        {
            if (IsActivationCurrent(version, lifetimeToken)) PlcStateText = T("RW_Debug_NotConnected");
            return;
        }

        _plcRefreshInFlight = true;
        try
        {
            RightWiperPlcAddresses a = _context.Addresses;
            using CancellationTokenSource cts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
            cts.CancelAfter(_context.StationSection.PlcCommandTimeoutMs);
            CancellationToken token = cts.Token;
            ushort start = await ReadPlcAsync<ushort>(a.Start, token).ConfigureAwait(true);
            ushort cylinderReady = await ReadPlcAsync<ushort>(a.CylinderReady, token).ConfigureAwait(true);
            ushort loadReady = await ReadPlcAsync<ushort>(a.LoadReady, token).ConfigureAwait(true);
            ushort photoReady = await ReadPlcAsync<ushort>(a.PhotoReady, token).ConfigureAwait(true);
            ushort alarm = await ReadPlcAsync<ushort>(a.Alarm, token).ConfigureAwait(true);
            string[] values;
            if (_context.ModuleId == RightWiperContext.VisionModuleIdValue)
            {
                ushort cameraTrigger = await ReadPlcAsync<ushort>(a.CameraTrigger, token).ConfigureAwait(true);
                double zeroAngle = await ReadPlcAsync<double>(a.ZeroAngle, token).ConfigureAwait(true);
                ushort cameraReady = await ReadPlcAsync<ushort>(a.CameraReady, token).ConfigureAwait(true);
                ushort direction = await ReadPlcAsync<ushort>(a.RotationDirection, token).ConfigureAwait(true);
                float speed = await ReadPlcAsync<float>(a.RotationalSpeed, token).ConfigureAwait(true);
                // 值数组必须与 PlcItems 的可读项顺序逐项对应（触发位 RW 也算可读项），少一项即越界。
                values =
                [
                    Format(start), Format(cylinderReady), Format(loadReady), Format(photoReady),
                    Format(alarm), Format(cameraTrigger), Format(zeroAngle), Format(cameraReady), Format(direction), Format(speed)
                ];
            }
            else
            {
                ushort heightTrigger = await ReadPlcAsync<ushort>(a.HeightTrigger, token).ConfigureAwait(true);
                float height = await ReadPlcAsync<float>(a.HeightValue, token).ConfigureAwait(true);
                ushort heightReady = await ReadPlcAsync<ushort>(a.HeightReady, token).ConfigureAwait(true);
                float speed = await ReadPlcAsync<float>(a.RotationalSpeed, token).ConfigureAwait(true);
                values =
                [
                    Format(start), Format(cylinderReady), Format(loadReady), Format(photoReady),
                    Format(alarm), Format(heightTrigger), Format(height), Format(heightReady), Format(speed)
                ];
            }
            EnsureActivation(version, lifetimeToken);
            int valueIndex = 0;
            for (int i = 0; i < PlcItems.Count; i++)
            {
                // 地址表声明 Write-only 的控制寄存器不读取，避免触发 PlcAccessGuard 权限拒绝。
                PlcItems[i].Value = PlcItems[i].Access == "W" ? T("RW_Debug_WriteOnly") : values[valueIndex++];
            }

            PlcStateText = T("RW_Debug_Connected");
            LastPlcReadText = DateTime.Now.ToString("HH:mm:ss");
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
        {
            // 页面已卸载：允许在途读取结束，但不更新或记录到旧页面。
        }
        catch (Exception ex)
        {
            if (!IsActivationCurrent(version, lifetimeToken)) return;
            PlcStateText = T("RW_Debug_ReadFailed");
            AppendResponse(string.Format(T("RW_Debug_PlcReadError"), ex.Message));
            AppLogger.Warn(
                string.Format(T("RW_Log_DebugPlcReadFailed"), StationName, ex.Message),
                "RightWiperMotor",
                category: LogCategory.Device);
        }
        finally
        {
            _plcRefreshInFlight = false;
        }
    }

    private async Task<T> ReadPlcAsync<T>(string address, CancellationToken token)
    {
        try
        {
            return await _context.PlcClient.ReadAsync<T>(address, token).WaitAsync(token).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw new TimeoutException(string.Format(LanguageManager.Instance["RW_Debug_PlcAddressTimeout"], address));
        }
    }

    #endregion

    #region Android（仅手动命令）

    private async Task<string> ConnectAndDescribeAsync(
        IBoardCommunicationClient board,
        CancellationToken token,
        int version)
    {
        bool connected = await board.ConnectAsync(token).ConfigureAwait(true);
        EnsureActivation(version, token);
        AndroidStateText = connected ? T("RW_Debug_Connected") : T("RW_Debug_ConnectFailed");
        return connected ? T("RW_Debug_ConnectSuccess") : T("RW_Debug_DeviceNotConnected");
    }

    private async Task RefreshAndroidAsync()
    {
        await ExecuteAndroidAsync(T("RW_Debug_CmdReadAll"), async (board, token, version) =>
        {
            bool connected = await board.ConnectAsync(token).ConfigureAwait(true);
            EnsureActivation(version, token);
            if (!connected)
            {
                throw new InvalidOperationException(T("RW_Debug_AndroidConnectFailed"));
            }

            string[] values = new string[AndroidItems.Count];
            for (int i = 0; i < AndroidItems.Count; i++)
            {
                AdbDjiRegister register = _androidRegisters[i];
                values[i] = Format(await board.ReadInt32Async(register, token).ConfigureAwait(true));
                EnsureActivation(version, token);
            }

            for (int i = 0; i < AndroidItems.Count; i++)
            {
                AndroidItems[i].Value = values[i];
            }

            AndroidStateText = T("RW_Debug_Connected");
            LastAndroidReadText = DateTime.Now.ToString("HH:mm:ss");
            return string.Join("；", AndroidItems.Select((item, index) => $"{item.Label}={values[index]}"));
        }, TimeSpan.FromSeconds(30)).ConfigureAwait(true);
    }

    private Task WriteAndroidAsync(string title, AdbDjiRegister register, int value)
        => ExecuteAndroidAsync(title, async (board, token, version) =>
        {
            bool connected = await board.ConnectAsync(token).ConfigureAwait(true);
            EnsureActivation(version, token);
            if (!connected)
            {
                throw new InvalidOperationException(T("RW_Debug_AndroidConnectFailed"));
            }

            await board.WriteInt32Async(register, value, token).ConfigureAwait(true);
            EnsureActivation(version, token);
            int echoed = await board.ReadInt32Async(register, token).ConfigureAwait(true);
            EnsureActivation(version, token);
            AndroidStateText = T("RW_Debug_Connected");
            return string.Format(T("RW_Debug_WriteResult"), register, value, echoed);
        });

    private async Task ExecuteAndroidAsync(
        string title,
        Func<IBoardCommunicationClient, CancellationToken, int, Task<string>> operation,
        TimeSpan? timeout = null)
    {
        int version;
        CancellationToken lifetimeToken;
        CancellationTokenSource operationCts;
        lock (_lifetimeLock)
        {
            if (_disposed || !_isActive) return;
            version = _activationVersion;
            lifetimeToken = _lifetimeCts.Token;
            if (!CanOperate)
            {
                AppendResponseForActivation(
                    string.Format(T("RW_Debug_Blocked"), title),
                    version,
                    lifetimeToken);
                return;
            }

            operationCts = CancellationTokenSource.CreateLinkedTokenSource(lifetimeToken);
            _activeAndroidOperation = operationCts;
            IsBusy = true;
        }

        AppendResponseForActivation($"[{DateTime.Now:HH:mm:ss}] > {title}", version, lifetimeToken);
        TimeSpan commandTimeout = timeout ?? CommandTimeout;
        operationCts.CancelAfter(commandTimeout);
        try
        {
            string result = await _context.ExecuteBoardDebugAsync(
                (board, token) => operation(board, token, version),
                operationCts.Token).ConfigureAwait(true);
            AppendResponseForActivation($"< {title}：{result}", version, lifetimeToken);
        }
        catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
        {
            // 页面已卸载：在途 ADB 调用收到取消，但不更新或记录到旧页面。
        }
        catch (OperationCanceledException)
        {
            AppendResponseForActivation(
                string.Format(T("RW_Debug_CommandTimeout"), title, commandTimeout.TotalSeconds),
                version,
                lifetimeToken);
        }
        catch (AdbCommandException ex)
        {
            if (!IsActivationCurrent(version, lifetimeToken)) return;
            string details = FormatAdbFailure(ex);
            AppendResponse($"! {title}：{details}");
            AppLogger.Error(
                string.Format(T("RW_Log_DebugCommandFailed"), StationName, title, details),
                ex,
                "RightWiperMotor",
                category: LogCategory.Device);
        }
        catch (Exception ex)
        {
            if (!IsActivationCurrent(version, lifetimeToken)) return;
            string details = ex.ToString();
            AppendResponse($"! {title}：{details}");
            AppLogger.Error(
                string.Format(T("RW_Log_DebugCommandFailed"), StationName, title, details),
                ex,
                "RightWiperMotor",
                category: LogCategory.Device);
        }
        finally
        {
            try
            {
                if (IsActivationCurrent(version, lifetimeToken))
                {
                    await Task.Delay(CommandCooldown, lifetimeToken).ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException) when (lifetimeToken.IsCancellationRequested)
            {
                // 卸载时同时结束界面冷却。
            }
            finally
            {
                lock (_lifetimeLock)
                {
                    if (ReferenceEquals(_activeAndroidOperation, operationCts))
                    {
                        _activeAndroidOperation = null;
                    }
                    if (IsActivationCurrent(version, lifetimeToken))
                    {
                        IsBusy = false;
                    }
                }
                operationCts.Dispose();
            }
        }
    }

    // 仅记录设备输出和退出码，不记录命令参数，避免泄漏凭据。
    private static string FormatAdbFailure(AdbCommandException ex)
        => string.Format(T("RW_Debug_AdbFailure"), ex.ExitCode) + Environment.NewLine
           + $"stdout:{Environment.NewLine}{ex.StandardOutput}{Environment.NewLine}"
           + $"stderr:{Environment.NewLine}{ex.StandardError}";

    #endregion

    private void BuildPlcItems()
    {
        RightWiperPlcAddresses a = _context.Addresses;
        AddPlc("RW_Debug_PlcStart", a.Start, "RW");
        AddPlc("RW_Debug_PlcCylinderControl", a.CylinderControl, "W");
        AddPlc("RW_Debug_PlcCylinderReady", a.CylinderReady, "RW");
        AddPlc("RW_Debug_PlcLoadControl", a.LoadControl, "W");
        AddPlc("RW_Debug_PlcLoadReady", a.LoadReady, "RW");
        AddPlc("RW_Debug_PlcPhotoControl", a.PhotoControl, "W");
        AddPlc("RW_Debug_PlcPhotoReady", a.PhotoReady, "RW");
        AddPlc("RW_Debug_PlcAlarm", a.Alarm, "R");
        if (_context.ModuleId == RightWiperContext.VisionModuleIdValue)
        {
            AddPlc("RW_Debug_PlcCameraTrigger", a.CameraTrigger, "RW");
            AddPlc("RW_Debug_PlcZeroAngle", a.ZeroAngle, "R");
            AddPlc("RW_Debug_PlcCameraReady", a.CameraReady, "RW");
            AddPlc("RW_Debug_PlcRotationDirection", a.RotationDirection, "R");
        }
        else
        {
            AddPlc("RW_Debug_PlcHeightTrigger", a.HeightTrigger, "RW");
            AddPlc("RW_Debug_PlcHeightValue", a.HeightValue, "R");
            AddPlc("RW_Debug_PlcHeightReady", a.HeightReady, "RW");
        }

        AddPlc("RW_Debug_PlcRotationalSpeed", a.RotationalSpeed, "R");
    }

    private void AddPlc(string labelKey, string address, string access)
        => PlcItems.Add(new DebugDataItemViewModel(labelKey, address, access, "U16"));

    private void BuildAndroidItems()
    {
        (string LabelKey, AdbDjiRegister Register, string Format)[] items = _context.ModuleId == RightWiperContext.VisionModuleIdValue
            ?
            [
                ("RW_Debug_AdbCurrent", AdbDjiRegister.RotatingMotorCurrent, "S32"),
                ("RW_Debug_AdbSpeed", AdbDjiRegister.OutputTerminalRotationalSpeed, "S32"),
                ("RW_Debug_AdbSpeedControl", AdbDjiRegister.OutputTerminalRotationalSpeedControl, "S32"),
                ("RW_Debug_AdbPotentiometer", AdbDjiRegister.PotentiometerVoltage, "S32"),
                ("RW_Debug_AdbSteppingCurrent", AdbDjiRegister.SteppingMotorSwingsOutCurrent, "S32"),
                ("RW_Debug_AdbLayoutControl", AdbDjiRegister.ProductLayoutControl, "S32"),
                ("RW_Debug_AdbZeroHall", AdbDjiRegister.ZeroHallState, "S32"),
            ]
            :
            [
                ("RW_Debug_AdbCurrent", AdbDjiRegister.RotatingMotorCurrent, "S32"),
                ("RW_Debug_AdbSpeed", AdbDjiRegister.OutputTerminalRotationalSpeed, "S32"),
                ("RW_Debug_AdbPotentiometer", AdbDjiRegister.PotentiometerVoltage, "S32"),
                ("RW_Debug_AdbSteppingCurrent", AdbDjiRegister.SteppingMotorSwingsOutCurrent, "S32"),
                ("RW_Debug_AdbLayoutControl", AdbDjiRegister.ProductLayoutControl, "S32"),
                ("RW_Debug_AdbVoltageControl", AdbDjiRegister.RotationalVoltageControl, "S32"),
            ];
        foreach ((string labelKey, AdbDjiRegister register, string format) in items)
        {
            AndroidItems.Add(new DebugDataItemViewModel(labelKey, register.ToString(), "R", format));
        }
    }

    private void AppendResponseForActivation(string line, int version, CancellationToken lifetimeToken)
    {
        if (IsActivationCurrent(version, lifetimeToken))
        {
            AppendResponse(line);
        }
    }

    private void AppendResponse(string line)
    {
        _responseLines.Enqueue(line);
        while (_responseLines.Count > MaxResponseLines)
        {
            _responseLines.Dequeue();
        }

        ResponseText = string.Join(Environment.NewLine, _responseLines);
    }

    private static string T(string key) => LanguageManager.Instance[key];

    private static string Format<T>(T value) => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "--";
}

/// <summary>调试页单行数据：名称、PLC 地址/Android 寄存器、当前值。</summary>
public sealed class DebugDataItemViewModel : ReactiveObject
{
    private string _value = "--";

    public DebugDataItemViewModel(string labelKey, string address, string access, string dataType)
    {
        LabelKey = labelKey;
        Address = address;
        Access = access;
        DataType = dataType;
    }

    public string LabelKey { get; }

    public string Label => LanguageManager.Instance[LabelKey];

    public string Address { get; }

    public string Access { get; }

    public string DataType { get; }

    public string Value
    {
        get => _value;
        set => this.RaiseAndSetIfChanged(ref _value, value);
    }

    public void RaiseLabelChanged() => this.RaisePropertyChanged(nameof(Label));
}
