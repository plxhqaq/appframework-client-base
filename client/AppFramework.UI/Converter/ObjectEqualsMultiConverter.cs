using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    public class ObjectEqualsMultiConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            try
            {
                if (values == null || values.Length < 3)
                {
                    // 默认可用
                    return true;
                }
                bool equals = Equals(values[0], values[1]);
                var mode = parameter as string;
                if (string.Equals(mode, "NotEqual", StringComparison.OrdinalIgnoreCase))
                {
                    return !equals;
                }
                return equals;
            }
            catch
            {
                // 异常情况下保持可用
                return true;
            }
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}