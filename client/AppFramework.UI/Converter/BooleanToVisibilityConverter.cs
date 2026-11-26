using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    public class BooleanToVisibilityConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool isVisibility = value is bool b && b;
            bool isInverse = parameter is string str && str.Equals("inverse", StringComparison.OrdinalIgnoreCase);

            if (isInverse)
            {
                return isVisibility ? Visibility.Collapsed : Visibility.Visible;
            }
            else
            {
                return isVisibility ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            bool isVisible = value is Visibility visibility && visibility == Visibility.Visible;
            bool isInverse = parameter is string str && str.Equals("inverse", StringComparison.OrdinalIgnoreCase);

            return isInverse ? !isVisible : isVisible;
        }
    }
}
