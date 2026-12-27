using System.Collections.ObjectModel;
using System.IO;
using System.Runtime.CompilerServices;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Services;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.RightWiperMotor.UI.ViewModels;

public sealed class RightWiperProfileSectionEditorViewModel : ViewModelBase, IProfileSectionEditor
{
    private RightWiperProfileSection _section = new();
    private Action _changed = () => { };
    private string _operatorName = string.Empty;
    private string _softwareVersion = AppInfoStore.Current.Version;

    public RightWiperProfileSectionEditorViewModel()
    {
        BrowseDriveLetterCommand = ReactiveCommand.Create(BrowseDriveLetter);
    }

    public ReactiveCommand<RxVoid, RxVoid> BrowseDriveLetterCommand { get; }

    public IModuleProfileSection? Section => _section;

    public ObservableCollection<RightWiperNumericItemViewModel> NumericItems { get; } = [];

    public IReadOnlyList<RightWiperAggregationOption> AggregationOptions { get; } =
    [
        new(RightWiperLoadSpeedAggregation.Max, "RW_AggregationMax"),
        new(RightWiperLoadSpeedAggregation.Min, "RW_AggregationMin"),
        new(RightWiperLoadSpeedAggregation.Average, "RW_AggregationAverage"),
    ];

    public RightWiperLoadSpeedAggregation SelectedAggregation
    {
        get => _section.LoadSpeedAggregation;
        set => Set(value, _section.LoadSpeedAggregation, value => _section.LoadSpeedAggregation = value);
    }

    public void Load(IModuleProfileSection? section, Action changed)
    {
        _changed = changed ?? (() => { });
        _section = section as RightWiperProfileSection ?? new RightWiperProfileSection();
        NumericItems.Clear();
        foreach (string key in _section.GetNumericItemOrder())
        {
            NumericItems.Add(new RightWiperNumericItemViewModel(
                key, _section.GetNumericItem(key), _changed, MoveItem));
        }

        RefreshMoveStates();
        this.RaisePropertyChanged(nameof(NumericItems));
        this.RaisePropertyChanged(nameof(SelectedAggregation));
        this.RaisePropertyChanged(nameof(TargetVoltageMv));
        this.RaisePropertyChanged(nameof(LoadVoltageMv));
        this.RaisePropertyChanged(nameof(SampleTimes));
        this.RaisePropertyChanged(nameof(SampleIntervalMs));
        this.RaisePropertyChanged(nameof(LoadSampleTimes));
        this.RaisePropertyChanged(nameof(LoadSampleIntervalMs));
        this.RaisePropertyChanged(nameof(LoadReverseSeconds));
        this.RaisePropertyChanged(nameof(SpeedCoefficient));
        this.RaisePropertyChanged(nameof(LayoutPauseSeconds));
        this.RaisePropertyChanged(nameof(TakebackPauseSeconds));
        this.RaisePropertyChanged(nameof(HeightReverseSeconds));
        this.RaisePropertyChanged(nameof(StepTimeoutSeconds));
        this.RaisePropertyChanged(nameof(PlcReadyTimeoutSeconds));
        this.RaisePropertyChanged(nameof(PlcReadyMaxAttempts));
        this.RaisePropertyChanged(nameof(DriveLetter));
        this.RaisePropertyChanged(nameof(StationId));
        this.RaisePropertyChanged(nameof(StationName));
        this.RaisePropertyChanged(nameof(TestSite));
        this.RaisePropertyChanged(nameof(ProjectName));
        this.RaisePropertyChanged(nameof(OperatorId));
        this.RaisePropertyChanged(nameof(TestSoftwareRevision));
        this.RaisePropertyChanged(nameof(PcName));
    }

    /// <summary>上移/下移一行；主页显示顺序与结果持久化顺序同步使用该顺序。</summary>
    private void MoveItem(RightWiperNumericItemViewModel item, int direction)
    {
        int index = NumericItems.IndexOf(item);
        int target = index + direction;
        if (index < 0 || target < 0 || target >= NumericItems.Count)
        {
            return;
        }

        NumericItems.Move(index, target);
        _section.NumericItemOrder = [.. NumericItems.Select(row => row.Key)];
        _changed();
        RefreshMoveStates();
    }

    private void RefreshMoveStates()
    {
        for (int index = 0; index < NumericItems.Count; index++)
        {
            NumericItems[index].SetMoveLimit(index > 0, index < NumericItems.Count - 1);
        }
    }

    private void Set<T>(T value, T current, Action<T> assign, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        assign(value);
        this.RaisePropertyChanged(name);
        _changed();
    }

    public int TargetVoltageMv { get => _section.TargetVoltageMv; set => Set(value, _section.TargetVoltageMv, value => _section.TargetVoltageMv = value); }
    public int LoadVoltageMv { get => _section.LoadVoltageMv; set => Set(value, _section.LoadVoltageMv, value => _section.LoadVoltageMv = value); }
    public int SampleTimes { get => _section.SampleTimes; set => Set(value, _section.SampleTimes, value => _section.SampleTimes = value); }
    public double SampleIntervalMs { get => _section.SampleIntervalMs; set => Set(value, _section.SampleIntervalMs, value => _section.SampleIntervalMs = value); }
    public int LoadSampleTimes { get => _section.LoadSampleTimes; set => Set(value, _section.LoadSampleTimes, value => _section.LoadSampleTimes = value); }
    public double LoadSampleIntervalMs { get => _section.LoadSampleIntervalMs; set => Set(value, _section.LoadSampleIntervalMs, value => _section.LoadSampleIntervalMs = value); }
    public double LoadReverseSeconds { get => _section.LoadReverseSeconds; set => Set(value, _section.LoadReverseSeconds, value => _section.LoadReverseSeconds = value); }
    public double SpeedCoefficient { get => _section.SpeedCoefficient; set => Set(value, _section.SpeedCoefficient, value => _section.SpeedCoefficient = value); }
    public double LayoutPauseSeconds { get => _section.LayoutPauseSeconds; set => Set(value, _section.LayoutPauseSeconds, value => _section.LayoutPauseSeconds = value); }
    public double TakebackPauseSeconds { get => _section.TakebackPauseSeconds; set => Set(value, _section.TakebackPauseSeconds, value => _section.TakebackPauseSeconds = value); }
    public double HeightReverseSeconds { get => _section.HeightReverseSeconds; set => Set(value, _section.HeightReverseSeconds, value => _section.HeightReverseSeconds = value); }
    public double StepTimeoutSeconds { get => _section.StepTimeoutSeconds; set => Set(value, _section.StepTimeoutSeconds, value => _section.StepTimeoutSeconds = value); }
    public double PlcReadyTimeoutSeconds { get => _section.PlcReadyTimeoutSeconds; set => Set(value, _section.PlcReadyTimeoutSeconds, value => _section.PlcReadyTimeoutSeconds = value); }
    public int PlcReadyMaxAttempts { get => _section.PlcReadyMaxAttempts; set => Set(value, _section.PlcReadyMaxAttempts, value => _section.PlcReadyMaxAttempts = value); }
    public RightWiperLoadSpeedAggregation LoadSpeedAggregation { get => _section.LoadSpeedAggregation; set => Set(value, _section.LoadSpeedAggregation, value => _section.LoadSpeedAggregation = value); }

    public string DriveLetter { get => _section.DriveLetter; set => Set(value, _section.DriveLetter, value => _section.DriveLetter = value); }
    public string StationId { get => _section.StationId; set => Set(value, _section.StationId, value => _section.StationId = value); }
    public string StationName { get => _section.StationName; set => Set(value, _section.StationName, value => _section.StationName = value); }
    public string TestSite { get => _section.TestSite; set => Set(value, _section.TestSite, value => _section.TestSite = value); }
    public string ProjectName { get => _section.ProjectName; set => Set(value, _section.ProjectName, value => _section.ProjectName = value); }
    // 操作员与测试软件版本随环境自动取值（当前登录用户 / 当前程序版本），档案内不提供编辑；
    // 固定格式文件的这两列同样取实时值，避免档案里残留旧账号/旧版本误导现场。
    public string OperatorId => _operatorName;
    public string TestSoftwareRevision => _softwareVersion;

    public void ApplyRuntimeContext(string operatorName, string softwareVersion)
    {
        _operatorName = operatorName ?? string.Empty;
        _softwareVersion = string.IsNullOrWhiteSpace(softwareVersion)
            ? AppInfoStore.Current.Version
            : softwareVersion;
        this.RaisePropertyChanged(nameof(OperatorId));
        this.RaisePropertyChanged(nameof(TestSoftwareRevision));
    }
    public string PcName { get => _section.PcName; set => Set(value, _section.PcName, value => _section.PcName = value); }

    private void BrowseDriveLetter()
    {
        Microsoft.Win32.OpenFolderDialog dialog = new()
        {
            Title = LanguageManager.Instance["RW_SaveRootPickTitle"],
            InitialDirectory = Directory.Exists(_section.DriveLetter) ? _section.DriveLetter : string.Empty,
        };

        if (dialog.ShowDialog() == true)
        {
            DriveLetter = dialog.FolderName;
        }
    }

    /// <summary>保存档案前确保固定格式文件目录存在（支持手动输入不存在的路径）。</summary>
    public void OnBeforeSave()
    {
        if (string.IsNullOrWhiteSpace(_section.DriveLetter))
        {
            return;
        }

        Directory.CreateDirectory(Path.GetFullPath(_section.DriveLetter));
    }
}

public sealed record RightWiperAggregationOption(RightWiperLoadSpeedAggregation Value, string LabelKey)
{
    public string Label => LanguageManager.Instance[LabelKey];
}

public sealed class RightWiperNumericItemViewModel : ViewModelBase
{
    private readonly RightWiperNumericItemSetting _setting;
    private readonly Action _changed;
    private bool _canMoveUp = true;
    private bool _canMoveDown = true;

    public RightWiperNumericItemViewModel(
        string key,
        RightWiperNumericItemSetting setting,
        Action changed,
        Action<RightWiperNumericItemViewModel, int> move)
    {
        Key = key;
        _setting = setting;
        _changed = changed;
        MoveUpCommand = ReactiveCommand.Create(() => move(this, -1));
        MoveDownCommand = ReactiveCommand.Create(() => move(this, 1));
        EditRangeCommand = ReactiveCommand.Create(() =>
        {
            string? edited = RangeEditorBridge.Edit(RangeText);
            if (edited is not null)
            {
                RangeText = edited;
            }
        });
    }

    /// <summary>档案持久化用的稳定键（属性名），测试项改名不影响顺序。</summary>
    public string Key { get; }

    public ReactiveCommand<RxVoid, RxVoid> EditRangeCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> MoveUpCommand { get; }

    public ReactiveCommand<RxVoid, RxVoid> MoveDownCommand { get; }

    public bool CanMoveUp { get => _canMoveUp; private set => this.RaiseAndSetIfChanged(ref _canMoveUp, value); }

    public bool CanMoveDown { get => _canMoveDown; private set => this.RaiseAndSetIfChanged(ref _canMoveDown, value); }

    internal void SetMoveLimit(bool canMoveUp, bool canMoveDown)
    {
        CanMoveUp = canMoveUp;
        CanMoveDown = canMoveDown;
    }

    public string TestName { get => _setting.TestName; set => Set(value, _setting.TestName, value => _setting.TestName = value); }
    public string RangeText { get => _setting.RangeText; set => Set(value, _setting.RangeText, value => _setting.RangeText = value); }
    public string Unit { get => _setting.Unit; set => Set(value, _setting.Unit, value => _setting.Unit = value); }
    public double CoefficientK { get => _setting.CoefficientK; set => Set(value, _setting.CoefficientK, value => _setting.CoefficientK = value); }
    public double CoefficientB { get => _setting.CoefficientB; set => Set(value, _setting.CoefficientB, value => _setting.CoefficientB = value); }

    private void Set<T>(T value, T current, Action<T> assign, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value))
        {
            return;
        }

        assign(value);
        this.RaisePropertyChanged(name);
        _changed();
    }
}
