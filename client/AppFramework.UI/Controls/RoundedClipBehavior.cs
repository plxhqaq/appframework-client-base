using System.Windows;
using System.Windows.Media;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 圆角裁切行为：给元素设置一个随自身尺寸实时重建的圆角矩形 Clip。
    /// </summary>
    /// <remarks>
    /// 为什么需要：WPF 的 Border.CornerRadius 只把「自身绘制的底色与描边」画成圆角，不会裁切子元素。
    /// 壳层内容卡里装的是整页视图，页面顶部标题条自带整宽白底，子元素的直角会把卡片圆角盖成直角，
    /// 所以必须在承载子树的 Grid 上显式裁圆角。
    /// 用法：&lt;Grid controls:RoundedClipBehavior.Radius="9"&gt;...&lt;/Grid&gt;，Radius=0 表示不裁。
    /// 开销：只在尺寸变化时重建一个 RectangleGeometry（每帧一个对象），可忽略。
    /// </remarks>
    public static class RoundedClipBehavior
    {
        /// <summary>圆角半径（设备无关像素）；小于等于 0 表示关闭裁切。</summary>
        public static readonly DependencyProperty RadiusProperty = DependencyProperty.RegisterAttached(
            "Radius", typeof(double), typeof(RoundedClipBehavior),
            new PropertyMetadata(0d, OnRadiusChanged));

        public static void SetRadius(DependencyObject element, double value) => element.SetValue(RadiusProperty, value);

        public static double GetRadius(DependencyObject element) => (double)element.GetValue(RadiusProperty);

        private static void OnRadiusChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not FrameworkElement element)
            {
                return;
            }

            // 幂等：先摘再挂，Radius 反复赋值时只保留一份订阅
            element.SizeChanged -= OnElementSizeChanged;
            if (GetRadius(element) > 0)
            {
                element.SizeChanged += OnElementSizeChanged;
            }

            Apply(element);
        }

        private static void OnElementSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (sender is FrameworkElement element)
            {
                Apply(element);
            }
        }

        private static void Apply(FrameworkElement element)
        {
            double radius = GetRadius(element);

            // 尺寸未成形（0）时不设裁切：此时 Clip 会等于空矩形，元素整个不可见
            if (radius <= 0 || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                element.Clip = null;
                return;
            }

            element.Clip = new RectangleGeometry(
                new Rect(0, 0, element.ActualWidth, element.ActualHeight), radius, radius);
        }
    }
}
