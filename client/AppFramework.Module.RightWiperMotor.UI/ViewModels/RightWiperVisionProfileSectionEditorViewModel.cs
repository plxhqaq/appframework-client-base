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

/// <summary>右边刷视觉检测档案段编辑器。</summary>
public sealed class RightWiperVisionProfileSectionEditorViewModel : ViewModelBase, IProfileSectionEditor
{
    private RightWiperVisionProfileSection _section = new();
    private Action _changed = () => { };
    private string _operatorName = string.Empty;
    private string _softwareVersion = AppInfoStore.Current.Version;

    public RightWiperVisionProfileSectionEditorViewModel()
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

    public void Load(IModuleProfileSection? section, Action changed)
    {
        _changed = changed ?? (() => { });
        _section = section as RightWiperVisionProfileSection ?? new RightWiperVisionProfileSection();
        NumericItems.Clear();
        foreach (string key in _section.GetNumericItemOrder())
        {
            NumericItems.Add(new RightWiperNumericItemViewModel(
                key, _section.GetNumericItem(key), _changed, MoveItem));
        }

        RefreshMoveStates();
        this.RaisePropertyChanged(nameof(NumericItems));
        this.RaisePropertyChanged(nameof(SelectedAggregation));
        this.RaisePropertyChanged(nameof(FirstSpeed));
        this.RaisePropertyChanged(nameof(SecondSpeed));
        this.RaisePropertyChanged(nameof(SpeedCoefficient));
        this.RaisePropertyChanged(nameof(ClosedLoopReadTimes));
        this.RaisePropertyChanged(nameof(ClosedLoopReadIntervalMs));
        this.RaisePropertyChanged(nameof(PlcUnloadReadSeconds));
        this.RaisePropertyChanged(nameof(PlcLoadReadSeconds));
        this.RaisePropertyChanged(nameof(LayoutPauseSeconds));
        this.RaisePropertyChanged(nameof(TakebackPauseSeconds));
        this.RaisePropertyChanged(nameof(PlcReadyTimeoutSeconds));
        this.RaisePropertyChanged(nameof(PlcReadyMaxAttempts));
        this.RaisePropertyChanged(nameof(ExpectedRotationDirection));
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

    public int FirstSpeed { get => _section.FirstSpeed; set => Set(value, _section.FirstSpeed, value => _section.FirstSpeed = value); }
    public int SecondSpeed { get => _section.SecondSpeed; set => Set(value, _section.SecondSpeed, value => _section.SecondSpeed = value); }
    public double SpeedCoefficient { get => _section.SpeedCoefficient; set => Set(value, _section.SpeedCoefficient, value => _section.SpeedCoefficient = value); }
    public int ClosedLoopReadTimes { get => _section.ClosedLoopReadTimes; set => Set(value, _section.ClosedLoopReadTimes, value => _section.ClosedLoopReadTimes = value); }
    public double ClosedLoopReadIntervalMs { get => _section.ClosedLoopReadIntervalMs; set => Set(value, _section.ClosedLoopReadIntervalMs, value => _section.ClosedLoopReadIntervalMs = value); }
    public double PlcUnloadReadSeconds { get => _section.PlcUnloadReadSeconds; set => Set(value, _section.PlcUnloadReadSeconds, value => _section.PlcUnloadReadSeconds = value); }
    public double PlcLoadReadSeconds { get => _section.PlcLoadReadSeconds; set => Set(value, _section.PlcLoadReadSeconds, value => _section.PlcLoadReadSeconds = value); }
    public double LayoutPauseSeconds { get => _section.LayoutPauseSeconds; set => Set(value, _section.LayoutPauseSeconds, value => _section.LayoutPauseSeconds = value); }
    public double TakebackPauseSeconds { get => _section.TakebackPauseSeconds; set => Set(value, _section.TakebackPauseSeconds, value => _section.TakebackPauseSeconds = value); }
    public double PlcReadyTimeoutSeconds { get => _section.PlcReadyTimeoutSeconds; set => Set(value, _section.PlcReadyTimeoutSeconds, value => _section.PlcReadyTimeoutSeconds = value); }
    public int PlcReadyMaxAttempts { get => _section.PlcReadyMaxAttempts; set => Set(value, _section.PlcReadyMaxAttempts, value => _section.PlcReadyMaxAttempts = value); }
    public ushort ExpectedRotationDirection { get => _section.ExpectedRotationDirection; set => Set(value, _section.ExpectedRotationDirection, value => _section.ExpectedRotationDirection = value); }
    public RightWiperLoadSpeedAggregation SelectedAggregation { get => _section.LoadSpeedAggregation; set => Set(value, _section.LoadSpeedAggregation, value => _section.LoadSpeedAggregation = value); }

    public string DriveLetter { get => _section.DriveLetter; set => Set(value, _section.DriveLetter, value => _section.DriveLetter = value); }
    public string StationId { get => _section.StationId; set => Set(value, _section.StationId, value => _section.StationId = value); }
    public string StationName { get => _section.StationName; set => Set(value, _section.StationName, value => _section.StationName = value); }
    public string TestSite { get => _section.TestSite; set => Set(value, _section.TestSite, value => _section.TestSite = value); }
    public string ProjectName { get => _section.ProjectName; set => Set(value, _section.ProjectName, value => _section.ProjectName = value); }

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
