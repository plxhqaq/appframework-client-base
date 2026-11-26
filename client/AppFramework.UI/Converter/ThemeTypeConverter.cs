using System.Globalization;
using System.Windows.Data;
using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Themes;

namespace AppFramework.UI.Converter
{
    public class ThemeTypeConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is ThemeTypes resultType)
            {
                return resultType.Toi18nString();
            }
            return string.Empty;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
