using AppFramework.Module.RightWiperMotor.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.RightWiperMotor.UI.Views;

/// <summary>
/// 右摆臂工位设置面板；硬件绑定面与 PLC 超时数字框统一走 ReactiveUI，
/// NumericUpDown.Value 为 double，VM 的 int 字段补双向转换。
/// </summary>
public partial class RightWiperStationSettingsPanelView : System.Windows.Controls.UserControl, IViewFor<RightWiperStationSettingsPanelViewModel>
{
    private RightWiperStationSettingsPanelViewModel? _viewModel;

    public RightWiperStationSettingsPanelViewModel? ViewModel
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
        set => ViewModel = value as RightWiperStationSettingsPanelViewModel;
    }

    public RightWiperStationSettingsPanelView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) => ViewModel = e.NewValue as RightWiperStationSettingsPanelViewModel;

        this.WhenActivated(disposables =>
        {
            this.OneWayBind(ViewModel, vm => vm.Hardware, v => v.HardwareHost.Content)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.PlcCommandTimeoutMs, v => v.CommandTimeoutUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
            this.Bind(ViewModel, vm => vm.PlcReadyTimeoutMs, v => v.ReadyTimeoutUpDown.Value,
                    value => (double)value, value => (int)value)
                .DisposeWith(disposables);
        });
    }
}
