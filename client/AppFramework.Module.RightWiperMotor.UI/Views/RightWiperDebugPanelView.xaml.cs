using AppFramework.Module.RightWiperMotor.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.RightWiperMotor.UI.Views;

/// <summary>右摆臂设备调试卡片；卡片私有 PLC 刷新生命周期与命令结果自动滚动在此托管。</summary>
public partial class RightWiperDebugPanelView : System.Windows.Controls.UserControl, IViewFor<RightWiperDebugPanelViewModel>
{
    private RightWiperDebugPanelViewModel? _viewModel;

    public RightWiperDebugPanelViewModel? ViewModel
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
        set => ViewModel = value as RightWiperDebugPanelViewModel;
    }

    public RightWiperDebugPanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => ViewModel = e.NewValue as RightWiperDebugPanelViewModel;

        // 卡片私有 PLC 定时器随视图加载/卸载启停（与宿主 200ms 刷新解耦）。
        Loaded += (_, _) => ViewModel?.StartPlcRefresh();
        Unloaded += (_, _) => ViewModel?.StopPlcRefresh();

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.StationName, v => v.StationNameText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.StationStateText, v => v.StationStateText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.PlcStateText, v => v.PlcStateText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.AndroidStateText, v => v.AndroidStateText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.PlcItems, v => v.PlcItemsControl.ItemsSource)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.LastPlcReadDisplayText, v => v.LastPlcReadText.Text)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.AndroidItems, v => v.AndroidItemsControl.ItemsSource)
                .DisposeWith(disposables);
            this.OneWayBind(ViewModel, vm => vm.LastAndroidReadDisplayText, v => v.LastAndroidReadText.Text)
                .DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.CanOperate, v => v.ManualControlsPanel.IsEnabled)
                .DisposeWith(disposables);
            // Android 卡片头部的「刷新」在手动控制区之外，单独跟随操作权限。
            this.OneWayBind(ViewModel, vm => vm.CanOperate, v => v.RefreshAndroidButton.IsEnabled)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.ConnectAndroidCommand, v => v.ConnectAndroidButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.RefreshAndroidCommand, v => v.RefreshAndroidButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.StopMotorCommand, v => v.StopMotorButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SwingOutCommand, v => v.SwingOutButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SwingInCommand, v => v.SwingInButton)
                .DisposeWith(disposables);
            this.BindCommand(ViewModel, vm => vm.SetVoltageCommand, v => v.SetVoltageButton)
                .DisposeWith(disposables);

            // VM 为 int、NumericUpDown.Value 为 double，补双向转换（同 ConnectionSettingView 数值端口写法）。
            this.Bind(ViewModel, vm => vm.VoltageValue, v => v.VoltageUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);

            this.OneWayBind(ViewModel, vm => vm.ResponseText, v => v.ResponseBox.Text)
                .DisposeWith(disposables);
        });
    }

    private void OnResponseTextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
        => ResponseBox.ScrollToEnd();
}
