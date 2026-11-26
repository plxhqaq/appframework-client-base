using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 嵌套滚动滚轮路由工具：挂在「作为页面内容使用、自身高度由内容撑开」的内层列表/表格控件上，
    /// 让滚轮不再被内层容器吞掉 —— 内层还能滚就归内层，内层滚不动或已到边界就逐级交给外层 ScrollViewer。
    /// </summary>
    /// <remarks>
    /// 用法：&lt;ListBox controls:ScrollWheelRouter.RouteToParent="True" ... /&gt;
    /// 为什么需要：WPF 的 ScrollViewer 只要自身参与竖向滚动，就会把 MouseWheel 标记为已处理（即使正处于
    /// 边界、再也滚不动），父级 ScrollViewer 再也收不到，表现为「鼠标停在条目上滚不动，只有落在容器之外
    /// 才能滚页面」，且该行为没有属性可关。
    /// 两道处理缺一不可：
    ///   1. PreviewMouseWheel（隧道阶段，早于子树内任何容器）先行判定：内层承接不了就直接转投外层并吞掉
    ///      原事件 —— 无论子树里哪一层想吞都吞不到，这也是唯一能绕开第三方容器吞事件的手段；
    ///   2. MouseWheel + handledEventsToo（冒泡阶段）兜底：内层把事件标记为已处理却没真正滚（边界/禁用）
    ///      时，仍把这一次滚轮交给外层，避免「死轮」。
    /// 适用边界：只处理竖向；只影响挂了本附加属性的控件，不挂则完全保持 WPF 原生行为。
    ///            位于有界区域（Grid Row="*" / MaxHeight）内需要自己滚动的列表不要挂，否则滚轮会被外层抢走。
    /// </remarks>
    public static class ScrollWheelRouter
    {
        /// <summary>置为 True 后，本控件子树内承接不了的滚轮事件交给外层可滚容器（而非被吞掉）。</summary>
        public static readonly DependencyProperty RouteToParentProperty = DependencyProperty.RegisterAttached(
            "RouteToParent", typeof(bool), typeof(ScrollWheelRouter),
            new PropertyMetadata(false, OnRouteToParentChanged));

        public static void SetRouteToParent(DependencyObject element, bool value) => element.SetValue(RouteToParentProperty, value);

        public static bool GetRouteToParent(DependencyObject element) => (bool)element.GetValue(RouteToParentProperty);

        // 同一次滚轮会先后经过隧道与冒泡两道处理器（WPF 全程复用同一个事件实例），
        // 记下隧道阶段已转投过的那个实例，冒泡阶段见到它就只清除不再重复转投，避免一次滚动两行
        [ThreadStatic] private static MouseWheelEventArgs? _forwarded;

        private static void OnRouteToParentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not UIElement owner) { return; }

            var tunnel = new MouseWheelEventHandler(OnTunnelMouseWheel);
            var bubble = new MouseWheelEventHandler(OnBubbleMouseWheel);

            if (Equals(e.NewValue, true))
            {
                owner.AddHandler(UIElement.PreviewMouseWheelEvent, tunnel, true);
                owner.AddHandler(UIElement.MouseWheelEvent, bubble, true);
            }
            else
            {
                owner.RemoveHandler(UIElement.PreviewMouseWheelEvent, tunnel);
                owner.RemoveHandler(UIElement.MouseWheelEvent, bubble);
            }
        }

        /// <summary>隧道阶段：内层承接不了 → 转投外层并吞掉原事件（此时子树还没有任何一层处理过）。</summary>
        private static void OnTunnelMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not DependencyObject owner || e.Handled || e.Delta == 0) { return; }

            var inner = FindInnerScrollViewer(e.OriginalSource, owner);
            if (inner != null && CanScroll(inner, e.Delta)) { return; }

            ForwardToAncestor(owner, e);
        }

        /// <summary>冒泡兜底：内层已把事件标记处理却没滚（边界/禁用）→ 这一次滚轮仍要交给外层。</summary>
        private static void OnBubbleMouseWheel(object sender, MouseWheelEventArgs e)
        {
            if (sender is not DependencyObject owner || !e.Handled || e.Delta == 0) { return; }

            if (ReferenceEquals(_forwarded, e)) { _forwarded = null; return; }

            var inner = FindInnerScrollViewer(e.OriginalSource, owner);
            if (inner != null && CanScroll(inner, e.Delta)) { return; }

            ForwardToAncestor(owner, e);
        }

        /// <summary>向上找第一个能承接本次滚动的 ScrollViewer，把滚轮事件原样转投给它。</summary>
        private static void ForwardToAncestor(DependencyObject owner, MouseWheelEventArgs e)
        {
            for (var current = GetParent(owner); current != null; current = GetParent(current))
            {
                if (current is not ScrollViewer viewer || !CanScroll(viewer, e.Delta)) { continue; }

                // 新事件以 bubbling 方式从外层自身起步，不会再经过本控件的隧道处理器，无递归风险
                viewer.RaiseEvent(new MouseWheelEventArgs(e.MouseDevice, e.Timestamp, e.Delta)
                {
                    RoutedEvent = UIElement.MouseWheelEvent,
                    Source = viewer
                });
                e.Handled = true;
                _forwarded = e;
                return;
            }
        }

        /// <summary>取事件源在本控件子树内的最近 ScrollViewer；取不到（含事件源就是本控件）返回 null。</summary>
        private static ScrollViewer? FindInnerScrollViewer(object originalSource, DependencyObject owner)
        {
            if (originalSource is not DependencyObject source || ReferenceEquals(source, owner)) { return null; }

            for (DependencyObject? current = source; current != null; current = GetParent(current))
            {
                // 先判 owner 再判 ScrollViewer：走到挂载元素说明中间没有内层容器
                if (ReferenceEquals(current, owner)) { return null; }
                if (current is ScrollViewer viewer) { return viewer; }
            }

            // 一路走到根都没命中 owner：事件源不在本控件子树内（异常路由），不猜内层
            return null;
        }

        private static bool CanScroll(ScrollViewer viewer, int delta)
        {
            if (viewer.VerticalScrollBarVisibility == ScrollBarVisibility.Disabled) { return false; }
            if (viewer.ScrollableHeight <= 0) { return false; }

            // 0.1 容差：LayoutRoundedPixels 关闭时偏移量为浮点，边界判断不能写 ==
            return delta < 0 ? viewer.VerticalOffset < viewer.ScrollableHeight - 0.1 : viewer.VerticalOffset > 0.1;
        }

        /// <summary>可视树优先，ContentElement（如 TextBlock 内的 Run）等不在可视树上的节点退回逻辑树。</summary>
        private static DependencyObject? GetParent(DependencyObject current)
        {
            if (current is Visual)
            {
                var visualParent = VisualTreeHelper.GetParent(current);
                if (visualParent != null) { return visualParent; }
            }

            return LogicalTreeHelper.GetParent(current);
        }
    }
}
