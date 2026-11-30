using System.Runtime.CompilerServices;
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

    public IModuleProfileSection? Section => _section;

    public IReadOnlyList<RightWiperNumericItemViewModel> NumericItems { get; private set; } = [];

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
        NumericItems = [.. _section.GetNumericItems().Select(item => new RightWiperNumericItemViewModel(item, _changed))];
        this.RaisePropertyChanged(nameof(NumericItems));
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
    public int ClosedLoopReadTimes { get => _section.ClosedLoopReadTimes; set => Set(value, _section.ClosedLoopReadTimes, value => _section.ClosedLoopReadTimes = value); }
    public double ClosedLoopReadIntervalMs { get => _section.ClosedLoopReadIntervalMs; set => Set(value, _section.ClosedLoopReadIntervalMs, value => _section.ClosedLoopReadIntervalMs = value); }
    public double PlcUnloadReadSeconds { get => _section.PlcUnloadReadSeconds; set => Set(value, _section.PlcUnloadReadSeconds, value => _section.PlcUnloadReadSeconds = value); }
    public double PlcLoadReadSeconds { get => _section.PlcLoadReadSeconds; set => Set(value, _section.PlcLoadReadSeconds, value => _section.PlcLoadReadSeconds = value); }
    public double LayoutPauseSeconds { get => _section.LayoutPauseSeconds; set => Set(value, _section.LayoutPauseSeconds, value => _section.LayoutPauseSeconds = value); }
    public double TakebackPauseSeconds { get => _section.TakebackPauseSeconds; set => Set(value, _section.TakebackPauseSeconds, value => _section.TakebackPauseSeconds = value); }
    public RightWiperLoadSpeedAggregation LoadSpeedAggregation { get => _section.LoadSpeedAggregation; set => Set(value, _section.LoadSpeedAggregation, value => _section.LoadSpeedAggregation = value); }
    public ushort ExpectedRotationDirection { get => _section.ExpectedRotationDirection; set => Set(value, _section.ExpectedRotationDirection, value => _section.ExpectedRotationDirection = value); }

    public string DriveLetter { get => _section.DriveLetter; set => Set(value, _section.DriveLetter, value => _section.DriveLetter = value); }
    public string StationId { get => _section.StationId; set => Set(value, _section.StationId, value => _section.StationId = value); }
    public string StationName { get => _section.StationName; set => Set(value, _section.StationName, value => _section.StationName = value); }
    public string TestSite { get => _section.TestSite; set => Set(value, _section.TestSite, value => _section.TestSite = value); }
    public string ProjectName { get => _section.ProjectName; set => Set(value, _section.ProjectName, value => _section.ProjectName = value); }
    public string OperatorId { get => _section.OperatorId; set => Set(value, _section.OperatorId, value => _section.OperatorId = value); }
    public string TestSoftwareRevision { get => _section.TestSoftwareRevision; set => Set(value, _section.TestSoftwareRevision, value => _section.TestSoftwareRevision = value); }
    public string PcName { get => _section.PcName; set => Set(value, _section.PcName, value => _section.PcName = value); }

    public string AdbPath { get => _section.AdbPath; set => Set(value, _section.AdbPath, value => _section.AdbPath = value); }
    public string AdbDeviceId { get => _section.AdbDeviceId; set => Set(value, _section.AdbDeviceId, value => _section.AdbDeviceId = value); }
    public int AdbCommandTimeoutMs { get => _section.AdbCommandTimeoutMs; set => Set(value, _section.AdbCommandTimeoutMs, value => _section.AdbCommandTimeoutMs = value); }
    public int AdbRateLimitMs { get => _section.AdbRateLimitMs; set => Set(value, _section.AdbRateLimitMs, value => _section.AdbRateLimitMs = value); }
}

public sealed record RightWiperAggregationOption(RightWiperLoadSpeedAggregation Value, string LabelKey)
{
    public string Label => LanguageManager.Instance[LabelKey];
}

public sealed class RightWiperNumericItemViewModel : ViewModelBase
{
    private readonly RightWiperNumericItemSetting _setting;
    private readonly Action _changed;

    public RightWiperNumericItemViewModel(RightWiperNumericItemSetting setting, Action changed)
    {
        _setting = setting;
        _changed = changed;
        EditRangeCommand = ReactiveCommand.Create(() =>
        {
            string? edited = RangeEditorBridge.Edit(RangeText);
            if (edited is not null)
            {
                RangeText = edited;
            }
        });
    }

    public ReactiveCommand<RxVoid, RxVoid> EditRangeCommand { get; }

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
