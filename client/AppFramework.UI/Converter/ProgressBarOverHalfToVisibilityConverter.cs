using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// [Value, Minimum, Maximum] → 填充是否已过半的可见性：过半时 Visible，未过半时 Collapsed。
    /// 参数带 <c>inverse</c> 则反向（未过半才 Visible）。
    ///
    /// 用途：条内居中的百分比文字有正、反两份叠放，靠这两个互斥可见性切换前景色 ——
    /// 文字压在条内填充上时用反白，压在空轨道上时用正文色，保证任一进度下都够对比度。
    /// </summary>
    public class ProgressBarOverHalfToVisibilityConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is not { Length: >= 3 } || values[0] is not double value
                || values[1] is not double minimum || values[2] is not double maximum)
            {
                return Visibility.Collapsed;
            }

            double range = maximum - minimum;
            bool overHalf = range > 0 && (value - minimum) / range >= 0.5;
            bool inverse = string.Equals(parameter as string, "inverse", StringComparison.OrdinalIgnoreCase);

            return overHalf != inverse ? Visibility.Visible : Visibility.Collapsed;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
