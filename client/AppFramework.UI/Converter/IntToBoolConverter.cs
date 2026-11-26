using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 整数转布尔值转换器。
    /// 当整数大于 0 时返回 true，等于 0 时返回 false。
    /// </summary>
    public class IntToBoolConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is int count)
            {
                return count > 0;
            }
            return false;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
