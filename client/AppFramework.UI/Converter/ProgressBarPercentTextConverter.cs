using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// [Value, Minimum, Maximum] → 百分比文字（"42%"）。
    /// 区间无效（Maximum ≤ Minimum）时给 0%，越界值钳到 0~100，避免绑定动画途中闪出负数/超 100。
    /// </summary>
    public class ProgressBarPercentTextConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is not { Length: >= 3 } || values[0] is not double value
                || values[1] is not double minimum || values[2] is not double maximum)
            {
                return string.Empty;
            }

            double range = maximum - minimum;
            double ratio = range > 0 ? (value - minimum) / range : 0;
            if (ratio < 0)
            {
                ratio = 0;
            }
            else if (ratio > 1)
            {
                ratio = 1;
            }

            return $"{(int)Math.Round(ratio * 100)}%";
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
