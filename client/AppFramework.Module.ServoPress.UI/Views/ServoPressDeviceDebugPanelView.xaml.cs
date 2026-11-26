// ============================================================================
//  文件：ServoPressDeviceDebugPanelView.xaml.cs
//  说明：伺服压机设备调试卡片的交互逻辑。视图只做两类事件转译：
//        · 点动按钮的「按下启动 / 松开停止」纯鼠标语义；
//        · 一次性动作按钮（使能/报警清除/回原/手自动/零点/零漂/单步触发）的 Click 转发。
//        命令本体与全部业务判定都在 ServoPressDeviceDebugPanelViewModel。
//        一次性动作不用 Command 绑定而走 Click + command.Execute()：ReactiveCommand
//        执行期会自动禁用，导致按钮 IsMouseOver 被重置、hover 淡入淡出重放（"闪一下"）；
//        忙碌反馈改由 ui:BusyFade 订阅命令 CanExecute 平滑过渡（与扭力调试页同源做法）。
// ============================================================================

using System.Windows;
using System.Windows.Input;
using AppFramework.Module.ServoPress.UI.ViewModels;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.Module.ServoPress.UI.Views
{
    /// <summary>
    /// ServoPressDeviceDebugPanelView.xaml 的交互逻辑（宿主「设备调试」页的工位卡片）。
    /// </summary>
    public partial class ServoPressDeviceDebugPanelView : System.Windows.Controls.UserControl
    {
        /// <summary>构造：仅装配 XAML 组件</summary>
        public ServoPressDeviceDebugPanelView()
        {
            InitializeComponent();
        }

        /// <summary>正点动按下：启动点动（方向位写 1）</summary>
        private void OnJogForwardDown(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogForwardStartCommand);

        /// <summary>正点动松开：停止点动（方向位写 0）</summary>
        private void OnJogForwardUp(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogForwardStopCommand);

        /// <summary>反点动按下</summary>
        private void OnJogBackwardDown(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogBackwardStartCommand);

        /// <summary>反点动松开</summary>
        private void OnJogBackwardUp(object sender, MouseButtonEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogBackwardStopCommand);

        /// <summary>正点动按钮失去鼠标捕获（拖出按钮/窗口失活）：补一次停止，避免持续点动</summary>
        private void OnJogForwardLostCapture(object sender, System.Windows.Input.MouseEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogForwardStopCommand);

        /// <summary>反点动按钮失去鼠标捕获：补一次停止</summary>
        private void OnJogBackwardLostCapture(object sender, System.Windows.Input.MouseEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.JogBackwardStopCommand);

        /// <summary>伺服使能</summary>
        private void OnServoEnableClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ServoEnableCommand);

        /// <summary>报警清除</summary>
        private void OnResetAlarmClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ResetAlarmCommand);

        /// <summary>复位回原</summary>
        private void OnHomeReturnClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.HomeReturnCommand);

        /// <summary>自动/手动切换</summary>
        private void OnToggleAutoManualClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ToggleAutoManualCommand);

        /// <summary>原点标定</summary>
        private void OnZeroPointClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ZeroPointCommand);

        /// <summary>零漂校正</summary>
        private void OnZeroDriftClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.ZeroDriftCommand);

        /// <summary>单步触发（步号由输入框绑定到 TriggerStepNumber）</summary>
        private void OnTriggerStepClick(object sender, RoutedEventArgs e)
            => ExecutePanelCommand(sender, vm => vm.TriggerStepCommand);

        /// <summary>转发面板命令（按钮的 DataContext 即工位面板；空引用时忽略）</summary>
        private static void ExecutePanelCommand(object sender,
            Func<ServoPressDeviceDebugPanelViewModel, ReactiveCommand<RxVoid, RxVoid>> selector)
        {
            if (sender is FrameworkElement { DataContext: ServoPressDeviceDebugPanelViewModel vm })
            {
                selector(vm).Execute().Subscribe();
            }
        }
    }
}
