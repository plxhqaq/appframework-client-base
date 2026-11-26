using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 通用枚举值与布尔值互转转换器
    /// - Convert: 当绑定的枚举值等于参数指定的枚举值时返回 true
    /// - ConvertBack: 当为 true 时返回参数指定的枚举值（用于双向绑定）
    /// 参数可以是枚举名称（字符串）或枚举的整型值（字符串/整型）
    /// </summary>
    public class EnumEqualsToBooleanConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value == null || parameter == null)
                return false;

            var enumType = value.GetType();
            if (!enumType.IsEnum)
                return false;

            var paramEnumValue = TryConvertParameterToEnum(parameter, enumType);
            if (paramEnumValue == null)
                return false;

            return value.Equals(paramEnumValue);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is bool isChecked && isChecked && targetType != null && targetType.IsEnum && parameter != null)
            {
                var paramEnumValue = TryConvertParameterToEnum(parameter, targetType);
                if (paramEnumValue != null)
                    return paramEnumValue;
            }

            return Binding.DoNothing;
        }

        private object? TryConvertParameterToEnum(object parameter, Type enumType)
        {
            try
            {
                if (parameter is string s)
                {
                    if (int.TryParse(s, out int intVal))
                    {
                        return Enum.ToObject(enumType, intVal);
                    }
                    return Enum.Parse(enumType, s, ignoreCase: true);
                }
                if (parameter is int i)
                {
                    return Enum.ToObject(enumType, i);
                }
                if (parameter.GetType().IsEnum)
                {
                    var underlying = System.Convert.ChangeType(parameter, Enum.GetUnderlyingType(parameter.GetType()));
                    if (underlying is int iv)
                        return Enum.ToObject(enumType, iv);

                    return Enum.Parse(enumType, parameter?.ToString() ?? string.Empty);
                }
            }
            catch
            {
                // 忽略解析错误并返回 null
            }

            return null;
        }
    }
}