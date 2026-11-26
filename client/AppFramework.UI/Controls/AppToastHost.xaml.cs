using System.Windows;
using System.Windows.Controls;
using AppFramework.UI.Notifications;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 顶部轻提示宿主：只显示 <see cref="ToastCenter.Items"/>，不决定留多久、留几条。
    /// 全程序应只有一个已加载的实例（挂在主窗口的内容区上层）。
    /// </summary>
    public partial class AppToastHost : UserControl
    {
        public AppToastHost()
        {
            InitializeComponent();
        }

        /// <summary>
        /// 宿主在册：通道据此判断"顶部提示看不看得见"。
        /// 未加载（主窗未建、宿主所在页被卸载）时 <see cref="ToastMessageChannel"/> 会退回 Growl，
        /// 避免提示被静默吞掉。
        /// </summary>
        private void OnHostLoaded(object sender, RoutedEventArgs e)
        {
            ToastCenter.Instance.IsHostReady = true;
        }

        private void OnHostUnloaded(object sender, RoutedEventArgs e)
        {
            ToastCenter.Instance.IsHostReady = false;
            // 宿主拆散后再不会有 MouseLeave，挂起中的条目必须交回 ToastCenter 收掉，否则永久残留
            ToastCenter.Instance.CancelHovering();
        }

        /// <summary>
        /// 鼠标进入卡片：只上报悬停态。时间到点时 ToastCenter 会把本条挂起而不开始退场；
        /// 已在退场（IsClosing）的条目不受影响，因此鼠标滑过不会出现"收一半又停下"的怪象。
        /// </summary>
        private void OnCardMouseEnter(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ToastItem item })
            {
                ToastCenter.Instance.SetHover(item, true);
            }
        }

        private void OnCardMouseLeave(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ToastItem item })
            {
                ToastCenter.Instance.SetHover(item, false);
            }
        }

        /// <summary>
        /// 点关闭：交给 ToastCenter 走与自动消失完全相同的退场路径
        /// （先播动画再从集合移除），本控件不自己从 Items 里删 ——
        /// 两处删同一个集合必然出现"删早了动画看不见 / 删晚了条目残留"的竞态。
        /// </summary>
        private void OnCloseClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: ToastItem item })
            {
                ToastCenter.Instance.Dismiss(item);
            }
        }
    }
}
