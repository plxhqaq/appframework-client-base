using System.Collections.Specialized;
using AppFramework.Module.RightWiperMotor.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;

namespace AppFramework.Module.RightWiperMotor.UI.Views;

/// <summary>TR155 右边刷工位主页；绑定统一走 ReactiveUI，模板内的行/日志项绑定保留在 XAML。</summary>
public partial class RightWiperStationView : System.Windows.Controls.UserControl, IViewFor<RightWiperStationViewModel>
{
    private RightWiperStationViewModel? _viewModel;

    public RightWiperStationViewModel? ViewModel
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
        set => ViewModel = value as RightWiperStationViewModel;
    }

    public RightWiperStationView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => ViewModel = e.NewValue as RightWiperStationViewModel;

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.StationName, v => v.StationNameText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.StateText, v => v.StateBadge.Content)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.Profiles, v => v.ProfileCombo.ItemsSource)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.SelectedProfile, v => v.ProfileCombo.SelectedItem)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.IsTesting, v => v.ProfileCombo.IsEnabled,
                    testing => !testing)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.ManualBarcode, v => v.ManualBarcodeBox.Text)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ClearBarcodeCommand, v => v.ClearBarcodeButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ConfirmBarcodeCommand, v => v.ConfirmBarcodeButton)
                .DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.TotalText, v => v.TotalValueText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.PassText, v => v.PassValueText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.FailText, v => v.FailValueText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.YieldText, v => v.YieldValueText.Text)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ResetStatisticsCommand, v => v.ResetStatisticsButton)
                .DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.CurrentSerialText, v => v.CurrentSerialValueText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.ElapsedText, v => v.ElapsedValueText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.OverallResultText, v => v.OverallResultTextBlock.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.OverallResultBackgroundBrush, v => v.OverallResultBorder.Background)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.OverallIsOk, v => v.OverallResultTextBlock.Foreground,
                    isOk => isOk is null ? FindBrush("SecondaryTextBrush") : FindBrush("ReverseTextBrush"))
                .DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.ResultItems, v => v.ResultGrid.ItemsSource)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.LogItems, v => v.LogListBox.ItemsSource)
                .DisposeWith(disposables);
            // 日志自上而下追加，新增一条后滚动到最新行，保持可读。
            if (ViewModel is { } logViewModel)
            {
                NotifyCollectionChangedEventHandler scroll = (_, e) =>
                {
                    if (e.Action == NotifyCollectionChangedAction.Add && LogListBox.Items.Count > 0)
                    {
                        LogListBox.ScrollIntoView(LogListBox.Items[^1]);
                    }
                };
                logViewModel.LogItems.CollectionChanged += scroll;
                new ActionDisposable(() => logViewModel.LogItems.CollectionChanged -= scroll)
                    .DisposeWith(disposables);
            }
            this.BindCommand(ViewModel, vm => vm.ClearLogCommand, v => v.ClearLogButton)
                .DisposeWith(disposables);
        });
    }

    private Brush FindBrush(string key) => TryFindResource(key) as Brush ?? Brushes.Transparent;

    private sealed class ActionDisposable(Action action) : IDisposable
    {
        public void Dispose() => action();
    }
}
