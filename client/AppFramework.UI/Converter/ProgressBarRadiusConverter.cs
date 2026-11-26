using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 条形进度模板的圆角/端帽尺寸换算（输入 = 控件 ActualHeight）。参数三取一：
    /// · <c>track</c>（缺省）→ <see cref="CornerRadius"/>(H/2)：轨道与指示条的胶囊圆角，显式按高度算，
    ///   高度可调时不必依赖 WPF 的半径钳制；
    /// · <c>capX</c> → H/2 ÷ 不定量缩放系数：不定量端帽的横向半径「预补偿」；
    /// · <c>capY</c> → H/2：不定量端帽的纵向半径。
    ///
    /// 【跨文件耦合】capX 的补偿量来自 Themes/Controls/AntProgress.xaml 中不定量 Storyboard 的 ScaleX
    /// 关键帧：该动画整程恒为 0.25（只平移 RenderTransformOrigin），因此把 Rectangle 的 RadiusX 放大
    /// 1/0.25 倍，缩放后端帽正好还原成 H/2 的正圆 —— 这就是「两端尖、中间鼓」透镜形变的修法。
    /// Border 的 CornerRadius 四角只能等距、无法做 X/Y 分离补偿，故不定量滑块改用 Rectangle。
    /// 改动画缩放值必须同步改 <see cref="IndeterminateScaleX"/>。
    /// </summary>
    public class ProgressBarRadiusConverter : IValueConverter
    {
        /// <summary>不定量滑块的横向缩放系数（与 AntProgress.xaml 的 ScaleTransform.ScaleX 关键帧同值）。</summary>
        private const double IndeterminateScaleX = 0.25;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // 首次布局前 ActualHeight 为 0：给 1 像素兜底半径，下一轮布局会自动重算
            double radius = value is double height && height > 0 ? height / 2 : 1;

            return (parameter as string) switch
            {
                "capX" => radius / IndeterminateScaleX,
                "capY" => radius,
                _ => new CornerRadius(radius),
            };
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
