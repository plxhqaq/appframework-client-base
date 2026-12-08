using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows.Threading;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.Services;
using AppFramework.Module.RightWiperMotor.States;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;
using MediaBrush = System.Windows.Media.Brush;
using WpfApplication = System.Windows.Application;

namespace AppFramework.Module.RightWiperMotor.UI.ViewModels;

/// <summary>TR155 右边刷自定义工位主页。</summary>
public sealed class RightWiperStationViewModel : ViewModelBase, IDisposable
{
    private const int MaxLogItems = 500;
    private readonly RightWiperContext _context;
    private readonly IProfileManager _profileManager;
    private readonly IConfigManager _configManager;
    private readonly IScanManager _scanManager;
    private readonly INotificationService _notification;
    private readonly RightWiperStatisticsService _statistics;

    // 确认动作由构造注入，测试可直接给出结果，避免在测试进程里弹模态窗
    private readonly Func<bool> _confirmResetStatistics;
    private readonly DispatcherTimer _elapsedTimer;
    private IReadOnlyList<string> _profiles;
    private string _selectedProfile;
    private string _manualBarcode = string.Empty;
    private string _currentStateName;
    private bool _resultReady;
    private bool _disposed;
    private IAndroidDevice? _subscribedAndroid;

    public RightWiperStationViewModel(
        RightWiperContext context,
        IProfileManager profileManager,
        IConfigManager configManager,
        IScanManager scanManager,
        INotificationService notification,
        RightWiperStatisticsService statistics,
        Func<bool>? confirmResetStatistics = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        _scanManager = scanManager ?? throw new ArgumentNullException(nameof(scanManager));
        _notification = notification ?? throw new ArgumentNullException(nameof(notification));
        _statistics = statistics ?? throw new ArgumentNullException(nameof(statistics));
        _confirmResetStatistics = confirmResetStatistics ?? ConfirmResetStatisticsDialog;
        _profiles = BuildProfiles();
        _selectedProfile = _profiles.Contains(context.ProfileName) ? context.ProfileName : string.Empty;
        _currentStateName = context.StateMachine.CurrentState;

        _context.StateMachine.StateChanged += OnStateChanged;
        _context.StateMachine.Faulted += OnStateMachineFaulted;
        _context.SerialNumberChanged += OnSerialNumberChanged;
        _context.ResultUpdated += OnResultUpdated;
        _context.ProgressReported += OnProgressReported;
        _context.NumericResultReported += OnNumericResultReported;
        _context.PlcClient.StateChanged += OnPlcStateChanged;
        _context.AndroidDeviceChanged += OnAndroidDeviceChanged;
        _subscribedAndroid = _context.AndroidDevice;
        if (_subscribedAndroid is not null)
        {
            _subscribedAndroid.StateChanged += OnAndroidStateChanged;
        }

        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        _profileManager.ProfilesChanged += OnProfilesChanged;
        _statistics.Changed += OnStatisticsChanged;

        ConfirmBarcodeCommand = ReactiveCommand.Create(ConfirmBarcode);
        ClearBarcodeCommand = ReactiveCommand.Create(ClearBarcode);
        ResetStatisticsCommand = ReactiveCommand.Create(ResetStatistics);
        ClearLogCommand = ReactiveCommand.Create(LogItems.Clear);
        PlcReconnectCommand = ReactiveCommand.CreateFromTask(ReconnectPlcAsync);
        AndroidReconnectCommand = ReactiveCommand.CreateFromTask(
            ReconnectAndroidAsync,
            this.WhenAnyValue(vm => vm.HasAndroid));

        _elapsedTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _elapsedTimer.Tick += OnElapsedTimerTick;
        RebuildResultRows();
        RefreshStatistics();
    }

    public string StationName => _context.StationName;
    public int StationNumber => _context.StationNumber;
    public string CurrentStateName => _currentStateName;
    public bool IsTesting => _context.IsTesting;
    public string StateText => _currentStateName switch
    {
        RightWiperStates.Wait => LanguageManager.Instance["RW_StateWait"],
        RightWiperStates.ScanCheck => LanguageManager.Instance["RW_StateScanCheck"],
        RightWiperStates.Running => LanguageManager.Instance["RW_StateRunning"],
        RightWiperStates.Completed => LanguageManager.Instance["RW_StateCompleted"],
        _ => _currentStateName,
    };

    public IReadOnlyList<string> Profiles => _profiles;
    public string SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            string profileName = value ?? string.Empty;
            if (profileName == _selectedProfile || _disposed)
            {
                return;
            }
            this.RaiseAndSetIfChanged(ref _selectedProfile, profileName);

            _context.ProfileName = profileName;
            _context.Profile = profileName.Length == 0 ? null : _profileManager.GetProfile(profileName);
            PersistProfileSelection(profileName);
            if (!IsTesting)
            {
                _resultReady = false;
                RebuildResultRows();
                RaiseResultProperties();
            }
        }
    }

    public string ManualBarcode
    {
        get => _manualBarcode;
        set => this.RaiseAndSetIfChanged(ref _manualBarcode, value);
    }

    public string CurrentSerialText => string.IsNullOrEmpty(_context.SerialNumber) ? "—" : _context.SerialNumber;
    public string ElapsedText => FormatElapsed(GetElapsed());
    public ReactiveCommand<RxVoid, RxVoid> ConfirmBarcodeCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> ClearBarcodeCommand { get; }

    public bool HasAndroid => _context.AndroidDevice is not null;
    public string PlcStateText => GetHardwareStateText(_context.PlcClient.State);
    public string AndroidStateText => GetHardwareStateText(_context.AndroidDevice?.State);
    public MediaBrush PlcStateBrush => GetHardwareStateBrush(_context.PlcClient.State);
    public MediaBrush AndroidStateBrush => GetHardwareStateBrush(_context.AndroidDevice?.State);
    public ReactiveCommand<RxVoid, RxVoid> PlcReconnectCommand { get; }
    public ReactiveCommand<RxVoid, RxVoid> AndroidReconnectCommand { get; }

    public int TotalCount { get; private set; }
    public int PassCount { get; private set; }
    public int FailCount { get; private set; }
    public string YieldText => $"{GetYield().ToString("F2", CultureInfo.CurrentCulture)}%";
    public string TotalText => TotalCount.ToString(CultureInfo.CurrentCulture);
    public string PassText => PassCount.ToString(CultureInfo.CurrentCulture);
    public string FailText => FailCount.ToString(CultureInfo.CurrentCulture);
    public ReactiveCommand<RxVoid, RxVoid> ResetStatisticsCommand { get; }

    public bool? OverallIsOk => !_resultReady || _context.CurrentSnapshot is null ? null : _context.CurrentSnapshot.OverallOk;
    public string OverallResultText => OverallIsOk switch
    {
        null => "N/A",
        true => LanguageManager.Instance["RW_Pass"],
        false => LanguageManager.Instance["RW_Fail"],
    };

    public ObservableCollection<RightWiperResultRowViewModel> ResultItems { get; } = [];
    public ObservableCollection<RightWiperLogEntryViewModel> LogItems { get; } = [];
    public ReactiveCommand<RxVoid, RxVoid> ClearLogCommand { get; }

    private IReadOnlyList<string> BuildProfiles() =>
        [string.Empty, .. _profileManager.GetProfileNamesByModule(_context.ModuleId).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];

    private void ConfirmBarcode() => _ = SubmitManualBarcodeAsync();

    private async Task SubmitManualBarcodeAsync()
    {
        string barcode = ManualBarcode?.Trim() ?? string.Empty;
        if (barcode.Length == 0)
        {
            barcode = DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        }

        try
        {
            _scanManager.NotifyManualSerialSubmitted(StationName);
            await _context.SubmitSerialNumberAsync(barcode).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppendLog(ex.Message);
        }
    }

    private void ClearBarcode()
    {
        ManualBarcode = string.Empty;
        _ = _context.ClearSerialNumberAndResetAsync();
    }

    private void PersistProfileSelection(string profileName)
    {
        try
        {
            _configManager.Update<StationSettings>(settings =>
            {
                StationHardwareConfig? station = settings.Stations.FirstOrDefault(
                    item => string.Equals(item.StationName, StationName, StringComparison.Ordinal));
                if (station is null)
                {
                    station = new StationHardwareConfig { StationName = StationName };
                    settings.Stations.Add(station);
                }
                station.ProfileName = profileName;
            });
        }
        catch (Exception ex)
        {
            AppendLog(ex.Message);
        }
    }

    private void OnStateChanged(object? sender, string state)
    {
        ExecuteOnUiThread(() =>
        {
            _currentStateName = state;
            this.RaisePropertyChanged(nameof(StateText));
            this.RaisePropertyChanged(nameof(CurrentStateName));
            this.RaisePropertyChanged(nameof(IsTesting));
            if (_context.GetPhase(state) == RuntimePhase.RunForward)
            {
                // 每次测试开始前清空运行日志，避免上一轮日志干扰本轮判读。
                LogItems.Clear();
                _resultReady = false;
                RebuildResultRows();
                RaiseResultProperties();
                _elapsedTimer.Start();
            }
            else if (_context.GetPhase(state) != RuntimePhase.Completed)
            {
                _elapsedTimer.Stop();
            }
            this.RaisePropertyChanged(nameof(ElapsedText));
        });
    }

    private void OnResultUpdated(object? sender, EventArgs e)
    {
        ExecuteOnUiThread(() =>
        {
            _resultReady = _context.CurrentSnapshot?.Completed == true;
            _elapsedTimer.Stop();
            ApplyResult();
        });
    }

    private void OnElapsedTimerTick(object? sender, EventArgs e)
        => this.RaisePropertyChanged(nameof(ElapsedText));

    private TimeSpan GetElapsed()
    {
        if (_context.TestStartedAt is not { } startedAt)
        {
            return TimeSpan.Zero;
        }
        TimeSpan elapsed = (_context.TestFinishedAt ?? DateTime.Now) - startedAt;
        return elapsed < TimeSpan.Zero ? TimeSpan.Zero : elapsed;
    }

    private static string FormatElapsed(TimeSpan value)
        => $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";

    private void RebuildResultRows()
    {
        ResultItems.Clear();
        IRightWiperProfileSection profile = GetProfileSection();
        foreach (RightWiperNumericItemSetting item in profile.GetOrderedNumericItems())
        {
            ResultItems.Add(new RightWiperResultRowViewModel(
                ResultItems.Count + 1, item.TestName, item.RangeText));
        }

        if (profile is RightWiperVisionProfileSection)
        {
            ResultItems.Add(new RightWiperResultRowViewModel(
                ResultItems.Count + 1,
                LanguageManager.Instance["RW_RotationDirection"],
                LanguageManager.Instance["RW_BooleanRange"]));
            ResultItems.Add(new RightWiperResultRowViewModel(
                ResultItems.Count + 1,
                LanguageManager.Instance["RW_TakebackHall"],
                LanguageManager.Instance["RW_BooleanRange"]));
        }
    }

    private void ApplyResult()
    {
        RightWiperTestSnapshot? snapshot = _context.CurrentSnapshot;
        IRightWiperProfileSection profile = GetProfileSection();
        IReadOnlyList<RightWiperNumericItemSetting> settings = profile.GetOrderedNumericItems();
        for (int i = 0; i < ResultItems.Count && i < settings.Count; i++)
        {
            RightWiperResultRowViewModel row = ResultItems[i];
            RightWiperNumericItemSetting setting = settings[i];
            row.ItemName = setting.TestName;
            row.RangeText = setting.RangeText;
            RightWiperNumericTestResult? result = snapshot?.NumericResults.FirstOrDefault(
                item => string.Equals(item.TestName, setting.TestName, StringComparison.Ordinal));
            row.ValueText = FormatNumeric(result?.Value, setting.Unit);
            row.IsOk = result?.IsOk;
        }

        if (profile is RightWiperVisionProfileSection && settings.Count + 2 <= ResultItems.Count)
        {
            ApplyBooleanResult(ResultItems[settings.Count], snapshot?.RotationDirectionPassed);
            ApplyBooleanResult(ResultItems[settings.Count + 1], snapshot?.TakebackHallPassed);
        }

        RaiseResultProperties();
    }

    private void ApplyBooleanResult(RightWiperResultRowViewModel row, bool? value)
    {
        row.ValueText = value switch
        {
            true => "true",
            false => "false",
            _ => "—",
        };
        row.IsOk = value;
    }

    private IRightWiperProfileSection GetProfileSection() => _context.ProfileSection
        ?? (_context.ModuleId == RightWiperContext.VisionModuleIdValue
            ? new RightWiperVisionProfileSection()
            : new RightWiperProfileSection());

    private string FormatNumeric(double? value, string unit)
        => value is null ? "—" : $"{FormatNumericValue(value.Value)} {unit}".TrimEnd();

    /// <summary>
    /// 数值显示跟随档案「浮点数精度」：开启时按配置位数收敛（与落库/落盘/上传同口径，
    /// 测高结果由 PLC 单精度浮点读入，不收敛会显示 float 尾差），关闭时沿用 3 位。
    /// 小数位用 # 结尾，不补零（与落库值一致）。
    /// </summary>
    private string FormatNumericValue(double value)
    {
        if (_context.Profile?.EffectiveSavedValueDecimalPlaces is not { } places)
        {
            return value.ToString("0.###", CultureInfo.CurrentCulture);
        }

        double rounded = SavedValueRounding.Round(value, places);
        string format = places > 0 ? "0." + new string('#', places) : "0";
        return rounded.ToString(format, CultureInfo.CurrentCulture);
    }

    private void RaiseResultProperties()
    {
        this.RaisePropertyChanged(nameof(OverallIsOk));
        this.RaisePropertyChanged(nameof(OverallResultText));
    }

    private void OnSerialNumberChanged(object? sender, EventArgs e)
        => ExecuteOnUiThread(() => this.RaisePropertyChanged(nameof(CurrentSerialText)));

    private void OnProgressReported(object? sender, RightWiperProgressEventArgs e)
        => ExecuteOnUiThread(() => AppendLog(e.Message));

    private void AppendLog(string message)
    {
        if (_disposed)
        {
            return;
        }
        LogItems.Add(new RightWiperLogEntryViewModel(DateTime.Now, message));
        while (LogItems.Count > MaxLogItems)
        {
            LogItems.RemoveAt(0);
        }
    }

    private void OnNumericResultReported(object? sender, RightWiperNumericResultEventArgs e)
        => ExecuteOnUiThread(() => ApplyLiveResult(e.Result));

    private void ApplyLiveResult(RightWiperNumericTestResult result)
    {
        RightWiperResultRowViewModel? row = ResultItems.FirstOrDefault(
            item => string.Equals(item.ItemName, result.TestName, StringComparison.Ordinal));
        if (row is null)
        {
            return;
        }
        row.ValueText = FormatNumeric(result.Value, result.Unit);
        row.IsOk = result.IsOk;
    }

    private void OnPlcStateChanged(object? sender, HardwareStateChangedEventArgs e)
        => ExecuteOnUiThread(RaiseHardwareProperties);

    private void OnAndroidStateChanged(object? sender, HardwareStateChangedEventArgs e)
        => ExecuteOnUiThread(RaiseHardwareProperties);

    private void OnAndroidDeviceChanged(object? sender, EventArgs e)
        => ExecuteOnUiThread(RebindAndroidSubscription);

    private void RebindAndroidSubscription()
    {
        if (_disposed)
        {
            return;
        }

        if (_subscribedAndroid is not null)
        {
            _subscribedAndroid.StateChanged -= OnAndroidStateChanged;
        }

        _subscribedAndroid = _context.AndroidDevice;
        if (_subscribedAndroid is not null)
        {
            _subscribedAndroid.StateChanged += OnAndroidStateChanged;
        }

        RaiseHardwareProperties();
    }

    private void RaiseHardwareProperties()
    {
        this.RaisePropertyChanged(nameof(HasAndroid));
        this.RaisePropertyChanged(nameof(PlcStateText));
        this.RaisePropertyChanged(nameof(AndroidStateText));
        this.RaisePropertyChanged(nameof(PlcStateBrush));
        this.RaisePropertyChanged(nameof(AndroidStateBrush));
    }

    private async Task ReconnectPlcAsync()
    {
        try
        {
            if (_context.PlcClient.State != HardwareConnectionState.Disconnected)
            {
                await _context.PlcClient.DisconnectAsync().ConfigureAwait(true);
            }
            await _context.PlcClient.ConnectAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppendLog(ex.Message);
        }
    }

    private async Task ReconnectAndroidAsync()
    {
        IAndroidDevice? device = _context.AndroidDevice;
        if (device is null)
        {
            return;
        }
        try
        {
            if (device.State != HardwareConnectionState.Disconnected)
            {
                await device.DisconnectAsync().ConfigureAwait(true);
            }
            await device.ConnectAsync().ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            AppendLog(ex.Message);
        }
    }

    private void OnStatisticsChanged(object? sender, EventArgs e)
        => ExecuteOnUiThread(RefreshStatistics);

    private void ResetStatistics()
    {
        if (_confirmResetStatistics())
        {
            // 清零前留操作记录：统计值本身会被清掉，日志里保留清零时的口径
            AppLogger.Info(
                $"工位 {StationName} 统计清零：清零前 总数={TotalCount}、合格={PassCount}、不合格={FailCount}",
                "RightWiperMotor",
                category: LogCategory.UserAction);
            _statistics.Reset(StationName);
        }
    }

    private static bool ConfirmResetStatisticsDialog() =>
        AntMessageBox.Show(
            LanguageManager.Instance["RW_ResetStatisticsConfirmMessage"],
            LanguageManager.Instance["RW_ResetStatistics"],
            System.Windows.MessageBoxButton.OKCancel,
            System.Windows.MessageBoxImage.Question) == System.Windows.MessageBoxResult.OK;

    private void RefreshStatistics()
    {
        RightWiperStatistics statistics = _statistics.Get(StationName);
        TotalCount = statistics.Total;
        PassCount = statistics.Pass;
        FailCount = statistics.Fail;
        this.RaisePropertyChanged(nameof(TotalCount));
        this.RaisePropertyChanged(nameof(PassCount));
        this.RaisePropertyChanged(nameof(FailCount));
        this.RaisePropertyChanged(nameof(TotalText));
        this.RaisePropertyChanged(nameof(PassText));
        this.RaisePropertyChanged(nameof(FailText));
        this.RaisePropertyChanged(nameof(YieldText));
    }

    private double GetYield()
    {
        RightWiperStatistics statistics = _statistics.Get(StationName);
        return statistics.Yield;
    }

    private void OnProfilesChanged(object? sender, EventArgs e)
    {
        ExecuteOnUiThread(() =>
        {
            _profiles = BuildProfiles();
            if (_selectedProfile.Length > 0 && !_profiles.Contains(_selectedProfile))
            {
                SelectedProfile = string.Empty;
            }
            else if (_selectedProfile.Length > 0)
            {
                _context.Profile = _profileManager.GetProfile(_selectedProfile);
            }
            this.RaisePropertyChanged(nameof(Profiles));
            if (!IsTesting)
            {
                _resultReady = false;
                RebuildResultRows();
                RaiseResultProperties();
            }
        });
    }

    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != "item[]")
        {
            return;
        }
        ExecuteOnUiThread(() =>
        {
            this.RaisePropertyChanged(nameof(StateText));
            RaiseHardwareProperties();
            RebuildResultRows();
            ApplyResult();
        });
    }

    private void OnStateMachineFaulted(object? sender, StateMachineFaultedEventArgs e)
    {
        ExecuteOnUiThread(() =>
        {
            AppendLog(e.Exception.Message);
            _notification.RaiseCard(
                $"RW_FAULT|{StationName}|{e.UtcTimestamp:yyyyMMddHHmmss}",
                AppMessageLevel.Error,
                StationName,
                $"{LanguageManager.Instance["RW_StateFault"]}: {e.Exception.Message}",
                ack: true,
                sticky: true);
        });
    }

    private void ExecuteOnUiThread(Action action)
    {
        if (_disposed)
        {
            return;
        }
        WpfApplication? application = WpfApplication.Current;
        if (application is null || application.Dispatcher.CheckAccess())
        {
            action();
            return;
        }
        application.Dispatcher.InvokeAsync(action);
    }

    private static string GetHardwareStateText(HardwareConnectionState? state) => state switch
    {
        null => LanguageManager.Instance["RW_NotBound"],
        HardwareConnectionState.Connected => LanguageManager.Instance["DH_State_Connected"],
        HardwareConnectionState.Connecting => LanguageManager.Instance["DH_State_Connecting"],
        HardwareConnectionState.Error => LanguageManager.Instance["DH_State_Error"],
        _ => LanguageManager.Instance["DH_State_Disconnected"],
    };

    private static MediaBrush GetHardwareStateBrush(HardwareConnectionState? state) => state switch
    {
        HardwareConnectionState.Connected => FindBrush("SuccessBrush"),
        HardwareConnectionState.Connecting => FindBrush("WarningBrush"),
        HardwareConnectionState.Error => FindBrush("DangerBrush"),
        _ => FindBrush("SecondaryTextBrush"),
    };

    private static MediaBrush FindBrush(string key)
        => WpfApplication.Current?.TryFindResource(key) as MediaBrush
           ?? MediaBrushesForResource.Gray;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;
        _elapsedTimer.Stop();
        _context.StateMachine.StateChanged -= OnStateChanged;
        _context.StateMachine.Faulted -= OnStateMachineFaulted;
        _context.SerialNumberChanged -= OnSerialNumberChanged;
        _context.ResultUpdated -= OnResultUpdated;
        _context.ProgressReported -= OnProgressReported;
        _context.NumericResultReported -= OnNumericResultReported;
        _context.PlcClient.StateChanged -= OnPlcStateChanged;
        _context.AndroidDeviceChanged -= OnAndroidDeviceChanged;
        if (_subscribedAndroid is not null)
        {
            _subscribedAndroid.StateChanged -= OnAndroidStateChanged;
        }
        LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
        _profileManager.ProfilesChanged -= OnProfilesChanged;
        _statistics.Changed -= OnStatisticsChanged;
    }

    private static class MediaBrushesForResource
    {
        public static MediaBrush Gray { get; } = System.Windows.Media.Brushes.Gray;
    }
}

public sealed class RightWiperResultRowViewModel : ReactiveObject
{
    private string _itemName;
    private string _rangeText;
    private string _valueText = "—";
    private bool? _isOk;

    public RightWiperResultRowViewModel(int rowNumber, string itemName, string rangeText)
    {
        RowNumber = rowNumber;
        _itemName = itemName;
        _rangeText = rangeText;
    }

    public int RowNumber { get; }
    public string ItemName { get => _itemName; set => this.RaiseAndSetIfChanged(ref _itemName, value); }
    public string RangeText { get => _rangeText; set => this.RaiseAndSetIfChanged(ref _rangeText, value); }
    public string ValueText { get => _valueText; set => this.RaiseAndSetIfChanged(ref _valueText, value); }
    public bool? IsOk
    {
        get => _isOk;
        set
        {
            bool changed = _isOk != value;
            this.RaiseAndSetIfChanged(ref _isOk, value);
            if (changed)
            {
                this.RaisePropertyChanged(nameof(ResultText));
            }
        }
    }
    public string ResultText => IsOk switch
    {
        true => LanguageManager.Instance["RW_Pass"],
        false => LanguageManager.Instance["RW_Fail"],
        _ => "—",
    };
}

public sealed record RightWiperLogEntryViewModel(DateTime Timestamp, string Message)
{
    public string TimestampText => Timestamp.ToString("HH:mm:ss", CultureInfo.CurrentCulture);
    public string DisplayText => $"{TimestampText}  {Message}";
}
