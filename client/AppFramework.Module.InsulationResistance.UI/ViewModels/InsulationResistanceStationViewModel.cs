using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using AppFramework.Communication.Upload;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.InsulationResistance.UI.ViewModels;

public sealed class InsulationResistanceStationViewModel : ViewModelBase, IDisposable
{
    private const string LogSource = "InsulationResistance";
    private readonly InsulationResistanceContext _context;
    private readonly IProfileManager _profileManager;
    private readonly IConfigManager _configManager;
    private readonly ITestResultPersistenceService _persistenceService;
    private readonly INotificationService _notification;
    private readonly SysSharedResources _sysSharedResources;
    private readonly ResultUploadPayloadAssembler? _uploadAssembler;
    private readonly ResultUploadDispatcher? _uploadDispatcher;
    private readonly UploadPlanProvider? _uploadPlanProvider;
    private readonly List<InsulationResistanceSubStationCardViewModel> _cards = [];
    private readonly object _lifecycleLock = new();
    private readonly HashSet<Task> _pendingSaves = [];
    private bool _disposed;
    private Task _drainTask = Task.CompletedTask;
    private IReadOnlyList<string> _profiles = [string.Empty];
    private string _selectedProfile = string.Empty;
    private string _manualBarcode = string.Empty;

    public InsulationResistanceStationViewModel(
        InsulationResistanceContext context,
        IProfileManager profileManager,
        IConfigManager configManager,
        ITestResultPersistenceService persistenceService,
        INotificationService notification,
        SysSharedResources sysSharedResources,
        ResultUploadPayloadAssembler? uploadAssembler = null,
        ResultUploadDispatcher? uploadDispatcher = null,
        UploadPlanProvider? uploadPlanProvider = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        _persistenceService = persistenceService ?? throw new ArgumentNullException(nameof(persistenceService));
        _notification = notification ?? throw new ArgumentNullException(nameof(notification));
        _sysSharedResources = sysSharedResources ?? throw new ArgumentNullException(nameof(sysSharedResources));
        _uploadAssembler = uploadAssembler;
        _uploadDispatcher = uploadDispatcher;
        _uploadPlanProvider = uploadPlanProvider;

        _profiles =
        [
            string.Empty,
            .. profileManager.GetProfileNamesByModule(context.ModuleId).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
        ];
        _selectedProfile = _profiles.Contains(context.ProfileName) ? context.ProfileName : string.Empty;

        foreach (InsulationResistanceSubStation sub in _context.StationSettings.SubStations.Where(s => s.Enabled))
        {
            InsulationResistanceSubStationCardViewModel card = new(sub.Name);
            _cards.Add(card);
            Cards.Add(card);
        }
        Cards.CollectionChanged += OnCardsChanged;
        _context.SubStationCompleted += OnSubStationCompleted;
        _context.ErrorReported += OnErrorReported;
        _context.StateMachine.StateChanged += OnStateChanged;
        _context.ResultUpdated += OnResultUpdated;
        LanguageManager.Instance.PropertyChanged += OnLanguageChanged;
        _profileManager.ProfilesChanged += OnProfilesChanged;

        RefreshPlaceholders();
        StartCommand = ReactiveCommand.CreateFromTask(StartAsync,
            this.WhenAnyValue(vm => vm.IsTesting, vm => vm.ManualBarcode, vm => vm.SelectedProfile,
                (testing, barcode, profile) => !testing && !string.IsNullOrWhiteSpace(barcode) && !string.IsNullOrWhiteSpace(profile)));
    }

    public string StationName => _context.StationName;
    public int StationNumber => _context.StationNumber;
    public string StationNumberText => StationNumber.ToString(CultureInfo.InvariantCulture);
    public string StateText => _context.IsTesting
        ? LanguageManager.Instance["IR_StateTesting"]
        : LanguageManager.Instance["IR_StateWait"];
    public bool IsTesting => _context.IsTesting;
    public IReadOnlyList<string> Profiles => _profiles;
    public string SelectedProfile
    {
        get => _selectedProfile;
        set
        {
            string profileName = value ?? string.Empty;
            string old = _selectedProfile;
            this.RaiseAndSetIfChanged(ref _selectedProfile, profileName);
            if (profileName == old)
            {
                return;
            }

            _context.ProfileName = profileName;
            _context.Profile = profileName.Length == 0
                ? null
                : _profileManager.GetProfile(profileName);
            RefreshPlaceholders();
            PersistProfileSelection(profileName);
        }
    }
    public ObservableCollection<InsulationResistanceSubStationCardViewModel> Cards { get; } = [];
    public int CardColumns => Cards.Count <= 1 ? 1 : 2;

    private void OnCardsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        this.RaisePropertyChanged(nameof(CardColumns));

    private void RefreshPlaceholders()
    {
        InsulationResistanceProfileSection? profile = _context.Profile?.ModuleSection as InsulationResistanceProfileSection;
        int? decimalPlaces = _context.Profile?.EffectiveSavedValueDecimalPlaces;
        foreach (InsulationResistanceSubStationCardViewModel card in _cards)
        {
            InsulationResistanceSubStation? sub = _context.StationSettings.SubStations.FirstOrDefault(s =>
                string.Equals(s.Name, card.Name, StringComparison.Ordinal));
            card.ShowPlaceholders(profile, 1, int.MaxValue, decimalPlaces);
        }
    }

    public string ManualBarcode
    {
        get => _manualBarcode;
        set
        {
            this.RaiseAndSetIfChanged(ref _manualBarcode, value);
            _context.SetPendingBarcode(value?.Trim() ?? string.Empty);
        }
    }

    /// <summary>手动启动（无 PLC 台架调试）：用主页手动条码启动全部启用子站。</summary>
    public ReactiveCommand<RxVoid, RxVoid> StartCommand { get; }

    private async Task StartAsync()
    {
        if (string.IsNullOrWhiteSpace(SelectedProfile))
        {
            _notification.RaiseCard(
                $"RT_START|{_context.ModuleId}|{StationName}|PROFILE", AppMessageLevel.Error,
                StationName, LanguageManager.Instance["RT_StartNoProfile"], ack: true, sticky: true);
            return;
        }
        try
        {
            _context.SetPendingBarcode(ManualBarcode.Trim());
            await _context.StartFromIdleAsync();
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"[{StationName}] 手动启动失败：{ex.Message}",
                LogSource, category: LogCategory.Test);
            _notification.RaiseCard(
                $"RT_START|{_context.ModuleId}|{StationName}", AppMessageLevel.Error,
                StationName, ex.Message, ack: true, sticky: true);
        }
    }

    private void OnSubStationCompleted(object? sender, InsulationResistanceSubStationCompletedEventArgs e)
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            ExecuteOnUIThread(() => _cards.FirstOrDefault(
                c => string.Equals(c.Name, e.SubStationName, StringComparison.Ordinal))?.UpdateResult(
                    e.Result, _context.Profile?.EffectiveSavedValueDecimalPlaces));
            Task saveTask = SaveAndUploadAsync(e);
            _pendingSaves.Add(saveTask);
            _ = saveTask.ContinueWith(completed =>
            {
                lock (_lifecycleLock) _pendingSaves.Remove(completed);
            }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    private void OnErrorReported(object? sender, StationErrorEventArgs e) =>
        ExecuteOnUIThread(() => _notification.RaiseCard(
            $"RT_ERROR|{_context.ModuleId}|{StationName}|{e.Message}", AppMessageLevel.Error,
            StationName, e.Message, ack: true, sticky: true));

    private async Task SaveAndUploadAsync(InsulationResistanceSubStationCompletedEventArgs e)
    {
        try
        {
            TestResultPersistenceContext persistenceContext = new()
            {
                StationNumber = StationNumber,
                StationName = StationName,
                SerialNumber = e.SerialNumber,
                ArchiveName = _context.ProfileName,
                StartedAt = e.StartedAt,
                FinishedAt = e.FinishedAt,
                ExecutionResult = e.Graph,
                ChartPng = null,
                PanelPng = null,
                ModuleId = _context.ModuleId,
                OperatorName = _sysSharedResources.NowLoginUser?.UserName ?? string.Empty,
                SavedValueDecimalPlaces = _context.Profile?.EffectiveSavedValueDecimalPlaces
            };
            PersistenceSaveResult saveResult = await Task.Run(
                () => _persistenceService.SaveAsync(persistenceContext)).ConfigureAwait(false);
            if (saveResult.FileFailure is { } kind)
            {
                string message = LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                    + (saveResult.FileMessage ?? FileSaveExceptionClassifier.LocalizedMessage(kind));
                _notification.RaiseCard(
                    $"RT_SAVE|{_context.ModuleId}|{StationName}|{e.SubStationName}|{e.SerialNumber}",
                    AppMessageLevel.Error, StationName, message, ack: true, sticky: true);
            }
            if (!saveResult.DatabaseSaved)
                _notification.RaiseCard(
                    $"RT_DB|{_context.ModuleId}|{StationName}|{e.SubStationName}|{e.SerialNumber}",
                    AppMessageLevel.Error, StationName,
                    $"入库失败，数据已写入 Spool 等待自动补传 (SN={saveResult.SerialNumber ?? "无"})",
                    ack: true, sticky: true);

            if (saveResult.DatabaseSaved && _uploadAssembler is not null && _uploadDispatcher is not null)
            {
                UploadPlan? plan = _uploadPlanProvider?.Build(persistenceContext, e.Graph);
                TestResultUploadPayload? payload = _uploadAssembler.Assemble(persistenceContext, plan);
                if (payload is not null)
                    await _uploadDispatcher.DispatchAsync(payload).ConfigureAwait(false);
            }
        }
        catch (Exception ex)
        {
            AppLogger.Error($"工位 {StationName} 子站 {e.SubStationName} 测试数据保存失败：{ex.Message}",
                ex, LogSource, category: LogCategory.Data);
            FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
            _notification.RaiseCard(
                $"RT_SAVE|{_context.ModuleId}|{StationName}|{e.SubStationName}|{e.SerialNumber}",
                AppMessageLevel.Error, StationName,
                LanguageManager.Instance["SVC_TestDataFileSaveFailedPrefix"]
                    + FileSaveExceptionClassifier.LocalizedMessage(kind), ack: true, sticky: true);
        }
    }

    private void OnStateChanged(object? sender, string e) => ExecuteOnUIThread(() =>
    {
        if (_context.IsTesting)
        {
            RefreshPlaceholders();
        }
        this.RaisePropertyChanged(nameof(StateText));
        this.RaisePropertyChanged(nameof(IsTesting));
    });
    private void OnResultUpdated(object? sender, EventArgs e) =>
        ExecuteOnUIThread(() => this.RaisePropertyChanged(nameof(StateText)));
    private void OnLanguageChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == "item[]")
            ExecuteOnUIThread(() => this.RaisePropertyChanged(nameof(StateText)));
    }
    private void OnProfilesChanged(object? sender, EventArgs e) => ExecuteOnUIThread(RefreshProfiles);

    private void RefreshProfiles()
    {
        List<string> profiles =
        [
            string.Empty,
            .. _profileManager.GetProfileNamesByModule(_context.ModuleId).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
        ];

        if (_selectedProfile.Length > 0 && !profiles.Contains(_selectedProfile))
        {
            SelectedProfile = string.Empty;
        }
        else if (_selectedProfile.Length > 0)
        {
            _context.Profile = _profileManager.GetProfile(_selectedProfile);
        }

        _profiles = profiles;
        this.RaisePropertyChanged(nameof(Profiles));
        RefreshPlaceholders();
    }

    /// <summary>
    /// 通过配置系统记录工位上一次选择的档案（写入 StationSettings.Stations 工位段，
    /// 应用程序启动时自动选中）
    /// </summary>
    private void PersistProfileSelection(string profileName)
    {
        try
        {
            _configManager.Update<StationSettings>(station =>
            {
                StationHardwareConfig? stationConfig = FindStationConfig(station.Stations, StationName);
                if (stationConfig is null)
                {
                    stationConfig = new StationHardwareConfig { StationName = StationName };
                    station.Stations.Add(stationConfig);
                }

                stationConfig.ProfileName = profileName;
            });
        }
        catch (Exception ex)
        {
            AppLogger.Error($"工位 {StationName} 档案选择持久化失败：{ex.Message}", ex, "InsulationResistance", category: LogCategory.Config);
        }
    }

    private static StationHardwareConfig? FindStationConfig(
        IReadOnlyList<StationHardwareConfig> stations, string stationName)
        => stations.FirstOrDefault(s =>
            string.Equals(s.StationName, stationName, StringComparison.OrdinalIgnoreCase));

    public void Dispose()
    {
        Task drainTask;
        lock (_lifecycleLock)
        {
            if (!_disposed)
            {
                _disposed = true;
                Cards.CollectionChanged -= OnCardsChanged;
                _context.SubStationCompleted -= OnSubStationCompleted;
                _context.ErrorReported -= OnErrorReported;
                _context.StateMachine.StateChanged -= OnStateChanged;
                _context.ResultUpdated -= OnResultUpdated;
                _profileManager.ProfilesChanged -= OnProfilesChanged;
                LanguageManager.Instance.PropertyChanged -= OnLanguageChanged;
                _drainTask = Task.WhenAll(_pendingSaves);
            }
            drainTask = _drainTask;
        }
        drainTask.GetAwaiter().GetResult();
    }
}
