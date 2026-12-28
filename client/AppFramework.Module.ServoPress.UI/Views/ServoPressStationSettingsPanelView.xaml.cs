// ============================================================================
//  文件：ServoPressStationSettingsPanelView.xaml.cs
//  说明：伺服压机硬件参数面板的后台代码。
//        面板字段全部直接绑定到 ServoPressStationSettingsPanelViewModel.Section.*
//        （50+ 个字段，不为每个字段再写一层代理），因此脏标记由本类在两个统一
//        时机上报：字段失焦（OnFieldLostFocus）与校正/补偿点行加载编号。
//        载入（Load）/写回（WriteTo）/校验（Validate）由 VM 承担。
// ============================================================================

using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Setting;
using HpUpDown = HandyControl.Controls.NumericUpDown;

namespace AppFramework.Module.ServoPress.UI.Views
{
    /// <summary>
    /// ServoPressStationSettingsPanelView.xaml 的交互逻辑（伺服压机硬件实例的参数区）。
    /// 由宿主硬件设置页「伺服压机」段按硬件实例经 IHardwareParametersPanel 创建，
    /// 并以隐式模板实例化，DataContext 即 <c>ServoPressStationSettingsPanelViewModel</c>。
    /// </summary>
    public partial class ServoPressStationSettingsPanelView : System.Windows.Controls.UserControl
    {
        /// <summary>构造：仅装配 XAML 组件</summary>
        public ServoPressStationSettingsPanelView()
        {
            InitializeComponent();
            DataContextChanged += OnDataContextChanged;
        }

        private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (DataContext is ServoPressStationSettingsPanelViewModel vm)
            {
                vm.ConfirmTriggerModeChange = mode =>
                {
                    string target = mode == ServoPressTriggerMode.Hybrid ? "混合触发" : "IO 触发";
                    string message = $"切换到“{target}”后，物理 IO 可直接启动压机，以下功能将不再支持/不可保证：\n"
                        + "1. 序列号先校验后测试与 MES 开工许可门控；\n"
                        + "2. 软件双 IO 触发逻辑（启动+第二触发点）；\n"
                        + "3. 软件按步序触发推进与软件暂停/跳步；\n"
                        + "4. 触发前软件联锁（急停硬件信号仍始终有效）。\n\n"
                        + "确认切换吗？";
                    return System.Windows.MessageBox.Show(message, "切换触发模式提示", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Warning) == System.Windows.MessageBoxResult.Yes;
                };
            }
        }

        /// <summary>
        /// 任意字段失焦即上报「已修改」（LostFocus 会从子控件冒泡上来，
        /// 同一轮多次上报只是重复置脏，无副作用）。
        /// </summary>
        private void OnFieldLostFocus(object sender, RoutedEventArgs e)
        {
            (DataContext as ServoPressStationSettingsPanelViewModel)?.MarkChanged();
        }

        /// <summary>校正/补偿点表格行首显示点序号（1 起，与 G1 区/2560 区地址顺序一致）</summary>
        private void OnPointRowLoading(object sender, DataGridRowEventArgs e)
        {
            e.Row.Header = (e.Row.GetIndex() + 1).ToString();
        }

        /// <summary>
        /// 滚轮穿透：鼠标悬停在「未获得键盘焦点」的数值输入框（hc:NumericUpDown）上时，
        /// 数值框默认会在 OnMouseWheel 里吞掉滚轮去改值（其内部 TextBox 聚焦判定），导致外层
        /// 设置区 ScrollViewer 无法用滚轮翻页。这里在隧道阶段拦截该情形：手动滚动最近的祖先
        /// ScrollViewer 并置 Handled，滚轮意图用于翻页而非改值。若数值框已聚焦（用户显式要调值）
        /// 或指针不在数值框上，则保持系统默认行为（改值 / 自然滚动），不做干预。
        /// </summary>
        private void OnPreviewMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (e.OriginalSource is not DependencyObject source)
            {
                return;
            }

            HpUpDown? upDown = FindAncestor<HpUpDown>(source);
            if (upDown is null || upDown.IsKeyboardFocusWithin)
            {
                return;
            }

            ScrollViewer? scroller = FindAncestor<ScrollViewer>(upDown);
            if (scroller is null || scroller.ComputedVerticalScrollBarVisibility != Visibility.Visible)
            {
                return;
            }

            scroller.ScrollToVerticalOffset(scroller.VerticalOffset - e.Delta);
            e.Handled = true;
        }

        /// <summary>沿可视树向上查找首个 <typeparamref name="T"/> 祖先（含自身），无则返回 null。</summary>
        private static T? FindAncestor<T>(DependencyObject current)
            where T : DependencyObject
        {
            while (current is not null and not T)
            {
                current = VisualTreeHelper.GetParent(current);
            }

            return current as T;
        }
    }
}
