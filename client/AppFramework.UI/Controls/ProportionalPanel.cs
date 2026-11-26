using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 比例定位面板：把子元素按 0~1 的 <see cref="RatioProperty"/> 挂在横向可用宽度的对应位置上，
    /// 定位锚点由子元素自身的 HorizontalAlignment 决定（Left=锚点为左缘，Center=锚点为中心，Right=锚点为右缘）。
    /// 典型用途是数值轴的刻度数字与引导线——它们需要精确落在同一个数值位置上。
    /// </summary>
    /// <remarks>
    /// 为什么不用「三列 Grid + 中间 0 像素列 + 居中溢出」的写法：Grid 在为非 Stretch 子元素算 arrange
    /// 矩形时取 min(列宽, DesiredSize)，列宽为 0 就把子元素压成 0 宽，TextBlock 与 Rectangle 都不再渲染，
    /// 结果是刻度和引导线整片消失（实机已复现）。而把中列改成 Auto 虽然能显示，列宽却等于文本宽度，
    /// 数字中心会偏离真实位置最多半个文本宽，读不出「这个数字对应条上哪一处」。
    /// Measure 阶段一律给子元素无限宽约束，子元素按自身内容测量，因此永不截断；
    /// 首尾元素若会溢出可视区，由本面板收敛到边界内。只读布局，不做任何动画。
    /// </remarks>
    public class ProportionalPanel : Panel
    {
        /// <summary>
        /// 子元素锚点在面板宽度上的相对位置（0 = 最左，1 = 最右），越界值按边界截断。
        /// 只需重排（AffectsParentArrange）：锚点变化不改变子元素自身 desired 尺寸。
        /// </summary>
        public static readonly DependencyProperty RatioProperty = DependencyProperty.RegisterAttached(
            "Ratio", typeof(double), typeof(ProportionalPanel),
            new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsParentArrange));

        public static void SetRatio(DependencyObject element, double value) => element.SetValue(RatioProperty, value);

        public static double GetRatio(DependencyObject element) => (double)element.GetValue(RatioProperty);

        protected override Size MeasureOverride(Size availableSize)
        {
            double height = 0;
            foreach (UIElement child in InternalChildren)
            {
                // 宽度不限：文本与线条都按内容测量；高度沿用外部约束，让 Stretch 的线条能量出铺满高度
                child.Measure(new Size(double.PositiveInfinity, availableSize.Height));
                height = Math.Max(height, child.DesiredSize.Height);
            }

            double width = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
            return new Size(width, height);
        }

        protected override Size ArrangeOverride(Size finalSize)
        {
            foreach (UIElement child in InternalChildren)
            {
                // 对齐偏好定义在 FrameworkElement 上；非 FrameworkElement 的子元素按居中 + 高度铺满处理
                FrameworkElement? element = child as FrameworkElement;

                double anchor = Math.Clamp(GetRatio(child), 0d, 1d) * finalSize.Width;
                double childWidth = child.DesiredSize.Width;
                VerticalAlignment verticalAlignment = element?.VerticalAlignment ?? VerticalAlignment.Stretch;
                bool stretchHeight = verticalAlignment == VerticalAlignment.Stretch;
                double childHeight = stretchHeight ? finalSize.Height : child.DesiredSize.Height;

                double left = element?.HorizontalAlignment switch
                {
                    HorizontalAlignment.Left => anchor,
                    HorizontalAlignment.Right => anchor - childWidth,
                    _ => anchor - childWidth / 2
                };
                // 首尾刻度按对齐方式仍会溢出一半文本宽，收敛回面板内，避免压到预览框的 Padding 上
                left = Math.Clamp(left, 0d, Math.Max(0d, finalSize.Width - childWidth));

                double top = verticalAlignment switch
                {
                    VerticalAlignment.Top => 0,
                    VerticalAlignment.Bottom => finalSize.Height - childHeight,
                    _ => (finalSize.Height - childHeight) / 2
                };

                child.Arrange(new Rect(left, top, childWidth, childHeight));
            }

            return finalSize;
        }
    }
}
