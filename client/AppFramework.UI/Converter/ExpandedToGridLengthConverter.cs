using System.Globalization;
using System.Windows;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>展开时内容行占满剩余高度（*），折叠时随内容收缩（Auto）。</summary>
    public class ExpandedToGridLengthConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) =>
            value is true ? new GridLength(1, GridUnitType.Star) : GridLength.Auto;

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) =>
            throw new NotSupportedException();
    }
}
