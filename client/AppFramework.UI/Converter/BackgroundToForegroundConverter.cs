using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 根据背景色明亮程度计算适合的文字颜色的转换器。
    /// 深色背景返回白色文字，浅色背景返回黑色文字。
    /// 支持 SolidColorBrush 和 LinearGradientBrush 类型。
    /// </summary>
    public class BackgroundToForegroundConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            Color color = Colors.Transparent;

            // 处理纯色背景
            if (value is SolidColorBrush solidBrush)
            {
                color = solidBrush.Color;
            }
            // 处理渐变背景
            else if (value is LinearGradientBrush gradientBrush && gradientBrush.GradientStops.Count > 0)
            {
                // 这里使用第一个渐变停止点的颜色作为代表色
                color = gradientBrush.GradientStops[0].Color;
            }

            // 计算背景色亮度（基于 WCAG 公式）
            double brightness = (color.R * 0.299 + color.G * 0.587 + color.B * 0.114) / 255.0;

            // 根据亮度选择前景色：亮色背景用黑色，暗色背景用白色
            return brightness > 0.5
                ? new SolidColorBrush(Colors.Black)
                : new SolidColorBrush(Colors.White);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // 不支持反向转换，ConvertBack 未实现
            throw new NotImplementedException();
        }
    }
}
