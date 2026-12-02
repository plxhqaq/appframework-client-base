using AppFramework.Module.RightWiperMotor.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.RightWiperMotor.UI.Views;

public partial class RightWiperVisionProfileSectionEditorView : System.Windows.Controls.UserControl, IViewFor<RightWiperVisionProfileSectionEditorViewModel>
{
    private RightWiperVisionProfileSectionEditorViewModel? _viewModel;

    public RightWiperVisionProfileSectionEditorViewModel? ViewModel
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
        set => ViewModel = value as RightWiperVisionProfileSectionEditorViewModel;
    }

    public RightWiperVisionProfileSectionEditorView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => ViewModel = e.NewValue as RightWiperVisionProfileSectionEditorViewModel;

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.NumericItems, v => v.RangesGrid.ItemsSource)
                .DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.FirstSpeed, v => v.FirstSpeedUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SecondSpeed, v => v.SecondSpeedUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SpeedCoefficient, v => v.SpeedCoefficientUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ExpectedRotationDirection, v => v.ExpectedDirectionUpDown.Value,
                    value => (double)value, value => (ushort)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ClosedLoopReadTimes, v => v.ReadTimesUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ClosedLoopReadIntervalMs, v => v.ReadIntervalUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.PlcUnloadReadSeconds, v => v.UnloadSecondsUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.PlcLoadReadSeconds, v => v.LoadSecondsUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.LayoutPauseSeconds, v => v.LayoutPauseUpDown.Value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.TakebackPauseSeconds, v => v.TakebackPauseUpDown.Value)
                .DisposeWith(disposables);

            this.Bind(ViewModel, vm => vm.EnableSingleItemFile, v => v.EnableSingleItemSwitch.IsChecked)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.EnableDailySummaryFile, v => v.EnableDailySummarySwitch.IsChecked)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.EnableStationSummaryFile, v => v.EnableStationSummarySwitch.IsChecked)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.TemplateVersion, v => v.TemplateVersionBox.Text)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.DriveLetter, v => v.DriveLetterBox.Text)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SummaryRoot, v => v.SummaryRootBox.Text)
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
