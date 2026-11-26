using System.Windows;
using System.Windows.Input;
using AppFramework.Module.VirtualPosition.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.VirtualPosition.UI.Views
{
    /// <summary>
    /// DeviceDebugPanelView.xaml 的交互逻辑（虚位测试工位调试卡片，镜像 TorqueTest 同名卡片）。
    /// 由宿主统一页经隐式 DataTemplate 实例化，DataContext 为 <see cref="StationDebugPanelViewModel"/>。
    /// JOG/轴复位按钮的按下/松开、系数输入框的失焦/回车经这里转发到对应命令（使用 Preview 事件确保按钮类处理器标记
    /// Handled 后仍可收到；鼠标移出按钮松开场景由按钮的鼠标捕获保证事件仍路由到按钮）。
    /// 按下类命令（JOG 启动/轴复位启动）内部先过 WS3 解锁门控，未解锁不下发 PLC。
    /// </summary>
    public partial class DeviceDebugPanelView : System.Windows.Controls.UserControl
    {
        public DeviceDebugPanelView()
        {
            InitializeComponent();
        }

        private void OnJogPositiveMouseDown(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogPositiveStartCommand);

        private void OnJogPositiveMouseUp(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogPositiveStopCommand);

        private void OnJogNegativeMouseDown(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogNegativeStartCommand);

        private void OnJogNegativeMouseUp(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogNegativeStopCommand);

        private void OnAxisResetMouseDown(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.AxisResetStartCommand);

        private void OnAxisResetMouseUp(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.AxisResetStopCommand);

        // 一次性操作按钮：用 Click 转发 command.Execute()（不经 Command→IsEnabled 链），
        // 避免 ReactiveCommand 执行期自动禁用重置 IsMouseOver 造成 hover 淡入淡出重放（"闪一下"）。
        // 忙碌反馈由 ui:BusyFade 订阅命令 CanExecute 平滑淡入淡出；重入由 ReactiveCommand 自身串行化保证。
        private void OnToggleAutoManualClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ToggleAutoManualCommand);

        private void OnAlarmResetClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.AlarmResetCommand);

        private void OnZeroPointSetClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ZeroPointSetCommand);

        private void OnToggleGratingClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ToggleGratingCommand);

        private void OnToggleScanClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ToggleScanCommand);

        /// <summary>系数输入框失焦：提交换算系数</summary>
        private void OnCoefficientLostFocus(object sender, KeyboardFocusChangedEventArgs e)
            => ExecuteChannelCommand(sender);

        /// <summary>系数输入框回车：提交换算系数</summary>
        private void OnCoefficientKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == Key.Enter)
            {
                ExecuteChannelCommand(sender);
            }
        }

        /// <summary>转发面板命令（按钮 DataContext 即工位面板）</summary>
        private static void ExecutePanelCommand(object sender,
            Func<StationDebugPanelViewModel, ReactiveCommand<RxVoid, RxVoid>> selector)
        {
            if (sender is FrameworkElement { DataContext: StationDebugPanelViewModel vm })
            {
                selector(vm).Execute().Subscribe();
            }
        }

        /// <summary>转发通道行命令（输入框 DataContext 即通道行）</summary>
        private static void ExecuteChannelCommand(object sender)
        {
            if (sender is FrameworkElement { DataContext: ChannelDebugItemViewModel vm })
            {
                vm.ApplyCoefficientCommand.Execute().Subscribe();
            }
        }
    }
}
