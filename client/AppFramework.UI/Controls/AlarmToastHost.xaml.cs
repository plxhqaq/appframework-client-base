using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AppFramework.UI.Notifications;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 右下角硬件报警宿主：只显示 <see cref="AlarmCenter.Items"/>，不决定去重、留多久、是否给确认按钮。
    /// 全程序应只有一个已加载的实例（挂在主窗口内容区的右下角上层）。
    /// </summary>
    public partial class AlarmToastHost : UserControl
    {
        public AlarmToastHost()
        {
            InitializeComponent();
        }

        /// <summary>宿主在册（供宿主就绪判定与调试；报警不经通道兜底，故未加载时条目仍在集合，重新加载即显示）。</summary>
        private void OnHostLoaded(object sender, RoutedEventArgs e)
        {
            AlarmCenter.Instance.IsHostReady = true;
        }

        private void OnHostUnloaded(object sender, RoutedEventArgs e)
        {
            AlarmCenter.Instance.IsHostReady = false;
        }

        /// <summary>点「确认」（Error 档）：交给 AlarmCenter 走与自动消失一致的退场动画路径。</summary>
        private void OnAckClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: AlarmItem item })
            {
                AlarmCenter.Instance.Dismiss(item);
            }
        }

        /// <summary>点标题栏关闭叉（两档均可）：同样交给 AlarmCenter 统一收口。</summary>
        private void OnDismissClick(object sender, RoutedEventArgs e)
        {
            if (sender is FrameworkElement { DataContext: AlarmItem item })
            {
                AlarmCenter.Instance.Dismiss(item);
            }
        }

        /// <summary>
        /// 点击卡片复制正文（仅 Copyable 卡片，如扫码回执）：把消息文本写入剪贴板。
        /// 落在关闭叉/确认按钮上的点击不触发复制（交回按钮自身处理）。
        /// </summary>
        private void OnCardCopyClick(object sender, MouseButtonEventArgs e)
        {
            if (sender is not FrameworkElement { DataContext: AlarmItem item } || !item.Copyable)
            {
                return;
            }

            // 点在按钮（关闭叉/确认）上时不复制：沿可视树向上判定命中源是否落在按钮内。
            if (e.OriginalSource is DependencyObject source && FindAncestor<ButtonBase>(source) is not null)
            {
                return;
            }

            try
            {
                Clipboard.SetText(item.Message);
                e.Handled = true;
            }
            catch
            {
                // 剪贴板被其它进程占用等瞬时失败：复制为锦上添花，不阻断交互。
            }
        }

        private static T? FindAncestor<T>(DependencyObject current) where T : DependencyObject
        {
            while (current is not null and not T)
            {
                current = VisualTreeHelper.GetParent(current);
            }

            return current as T;
        }
    }
}
