using System.Globalization;
using System.Windows.Data;
using System.Windows.Media;
using AppFramework.Entity.History.Base;

namespace AppFramework.Converters
{
    /// <summary>
    /// 测试结果类型转颜色转换器。
    /// </summary>
    public class ResultTypeToBrushConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is ResultType resultType)
            {
                switch (resultType)
                {
                    case ResultType.OK:
                        return new SolidColorBrush(Colors.Green);
                    case ResultType.NG:
                        return new SolidColorBrush(Colors.Red);
                    case ResultType.None:
                    default:
                        return new SolidColorBrush(Colors.Gray);
                }
            }
            return new SolidColorBrush(Colors.Gray);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
