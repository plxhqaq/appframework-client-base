using AppFramework.ViewModels.Setting;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.View.Setting
{
    /// <summary>
    /// HardwareSettingView.xaml 的交互逻辑
    /// </summary>
    public partial class HardwareSettingView : IViewFor<HardwareSettingViewModel>
    {
        private HardwareSettingViewModel? _viewModel;
        public HardwareSettingViewModel? ViewModel
        {
            get => _viewModel;
            set { _viewModel = value; DataContext = value; }
        }
        object? IViewFor.ViewModel { get => ViewModel; set => ViewModel = value as HardwareSettingViewModel; }

        public HardwareSettingView(HardwareSettingViewModel hardwareSettingViewModel)
        {
            InitializeComponent();
            ViewModel = hardwareSettingViewModel;

            // G8-5：只迁根 DataContext 作用域的平铺绑定到 WhenActivated。
            // 本页绑定的绝大部分（工位/采集器/PLC/伺服压机/扫码枪/仪器/安卓七套 ItemsControl.ItemTemplate 内的行项编辑器）属于模板作用域（绑 item VM）。
            // 包括 SelectedValue/SelectedValuePath 组合框与 Remove*Command（带 CommandParameter + RelativeSource 回找 UserControl）——均保留在 XAML，不入本迁移。
            this.WhenActivated(disposables =>
            {
                // 工位数量：VM 为 int、hc:NumericUpDown.Value 为 double，补双向转换以保持与 WPF 数值转换等价
                this.Bind(ViewModel, vm => vm.StationCount, view => view.StationCountUpDown.Value,
                    v => (double)v, v => (int)v).DisposeWith(disposables);

                // 七套设备集合 ItemsSource（ObservableCollection get-only → OneWayBind，经类型转换到 IEnumerable）
                this.OneWayBind(ViewModel, vm => vm.Stations, view => view.StationsItemsControl.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Collectors, view => view.CollectorsItemsControl.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Plcs, view => view.PlcsItemsControl.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.ServoPresses, view => view.ServoPressesItemsControl.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Scanners, view => view.ScannersItemsControl.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.Instruments, view => view.InstrumentsItemsControl.ItemsSource).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.AndroidDevices, view => view.AndroidDevicesItemsControl.ItemsSource).DisposeWith(disposables);

                // 添加设备命令 + 权限可用性（CanAdd 为 ObservableAsPropertyHelper<bool> 只读）
                this.BindCommand(ViewModel, vm => vm.AddCollectorCommand, view => view.AddCollectorButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanAdd, view => view.AddCollectorButton.IsEnabled).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddPlcCommand, view => view.AddPlcButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanAdd, view => view.AddPlcButton.IsEnabled).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddServoPressCommand, view => view.AddServoPressButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanAdd, view => view.AddServoPressButton.IsEnabled).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddScannerCommand, view => view.AddScannerButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanAdd, view => view.AddScannerButton.IsEnabled).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddInstrumentCommand, view => view.AddInstrumentButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanAdd, view => view.AddInstrumentButton.IsEnabled).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.AddAndroidDeviceCommand, view => view.AddAndroidDeviceButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanAdd, view => view.AddAndroidDeviceButton.IsEnabled).DisposeWith(disposables);

                // 底部功能栏：重置默认/重置/保存 + 权限 + SaveButtonControl.SaveButtonState 双向（自定义 DP 默认双向）
                this.BindCommand(ViewModel, vm => vm.ResetToDefaultCommand, view => view.ResetToDefaultButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanReset, view => view.ResetToDefaultButton.IsEnabled).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.ResetCommand, view => view.ResetButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanReset, view => view.ResetButton.IsEnabled).DisposeWith(disposables);
                this.BindCommand(ViewModel, vm => vm.SaveCommand, view => view.SaveButton).DisposeWith(disposables);
                this.OneWayBind(ViewModel, vm => vm.CanSave, view => view.SaveButton.IsEnabled).DisposeWith(disposables);
                this.Bind(ViewModel, vm => vm.ButtonState, view => view.SaveButton.SaveButtonState).DisposeWith(disposables);
            });
        }
    }
}
