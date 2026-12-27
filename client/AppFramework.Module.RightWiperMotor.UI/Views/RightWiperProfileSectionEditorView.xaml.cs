using AppFramework.Module.RightWiperMotor.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.RightWiperMotor.UI.Views;

/// <summary>
/// TR155 档案段编辑器；字段绑定统一走 ReactiveUI，模板内行项绑定与语言资源保留在 XAML。
/// NumericUpDown.Value 为 double，int/ushort 字段补双向转换；ComboBox 的枚举 SelectedValue
/// 沿用 XAML（object DP 装箱 null 风险，同 ConnectionSettingView 的端口约定）。
/// </summary>
public partial class RightWiperProfileSectionEditorView : System.Windows.Controls.UserControl, IViewFor<RightWiperProfileSectionEditorViewModel>
{
    private RightWiperProfileSectionEditorViewModel? _viewModel;

    public RightWiperProfileSectionEditorViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value))
            {
                return;
            }

            _viewModel = value;
            DataContext = value;
        }
    }

    object? IViewFor.ViewModel
    {
        get => ViewModel;
        set => ViewModel = value as RightWiperProfileSectionEditorViewModel;
    }

    public RightWiperProfileSectionEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => ViewModel = e.NewValue as RightWiperProfileSectionEditorViewModel;

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.NumericItems, v => v.RangesGrid.ItemsSource)
                .DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.TargetVoltageMv, v => v.TargetVoltageUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.LoadVoltageMv, v => v.LoadVoltageUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SampleTimes, v => v.SampleTimesUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SampleIntervalMs, v => v.SampleIntervalUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.LoadSampleTimes, v => v.LoadSampleTimesUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.LoadSampleIntervalMs, v => v.LoadSampleIntervalUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.LoadReverseSeconds, v => v.LoadReverseUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SpeedCoefficient, v => v.SpeedCoefficientUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.LayoutPauseSeconds, v => v.LayoutPauseUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.TakebackPauseSeconds, v => v.TakebackPauseUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.HeightReverseSeconds, v => v.HeightReverseUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.StepTimeoutSeconds, v => v.StepTimeoutUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.PlcReadyTimeoutSeconds, v => v.PlcReadyTimeoutUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.PlcReadyMaxAttempts, v => v.PlcReadyAttemptsUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.DriveLetter, v => v.DriveLetterBox.Text)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.StationId, v => v.StationIdBox.Text)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.StationName, v => v.StationNameBox.Text)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.TestSite, v => v.TestSiteBox.Text)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ProjectName, v => v.ProjectNameBox.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.OperatorId, v => v.OperatorIdBox.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.TestSoftwareRevision, v => v.SoftwareRevisionBox.Text)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.PcName, v => v.PcNameBox.Text)
                .DisposeWith(disposables);
        });
    }
}
