using System.Globalization;
using System.Windows.Data;
using AppFramework.Entity.History.Base;

namespace AppFramework.Converters
{
    /// <summary>
    /// 测试结果类型转换 
    /// </summary>
    public class ResultTypeConverter : IValueConverter
    {
        /// <summary>
        /// 将ResultType枚举值转换为显示名称
        /// </summary>
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is ResultType resultType)
            {
                return ResultTypeValues.GetDisplayName(resultType);
            }
            return string.Empty;
        }

        /// <summary>
        /// 将显示名称转换为ResultType枚举值（未实现）
        /// </summary>
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotImplementedException();
        }
    }
}
