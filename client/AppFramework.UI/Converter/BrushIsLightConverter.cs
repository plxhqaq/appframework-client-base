using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 将背景笔刷转换为是否为浅色背景的布尔值。
    /// 亮度 > 0.5 认为是浅色背景，返回 true；否则返回 false。
    /// 支持 SolidColorBrush 与 LinearGradientBrush。
    /// </summary>
    public class BrushIsLightConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            Color color = Colors.Transparent;

            if (value is SolidColorBrush solid)
            {
                color = solid.Color;
            }
            else if (value is LinearGradientBrush gradient && gradient.GradientStops.Count > 0)
            {
                color = gradient.GradientStops[0].Color;
            }
            else
            {
                // 未识别的类型，默认认为非浅色背景
                return false;
            }

            double brightness = (color.R * 0.299 + color.G * 0.587 + color.B * 0.114) / 255.0;
            return brightness > 0.5;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}