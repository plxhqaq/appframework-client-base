using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 将字符串路径转换为 Uri 对象的转换器。
    /// 用于 Hyperlink 控件正确绑定文件路径。
    /// </summary>
    public class StringToUriConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is string filePath && !string.IsNullOrEmpty(filePath))
            {
                try
                {
                    // 检查文件路径是否存在
                    if (System.IO.File.Exists(filePath))
                    {
                        return new Uri(filePath);
                    }
                    // 如果文件不存在，仍然返回 Uri 对象，但 Hyperlink 在点击时会处理不存在的情况
                    return new Uri(filePath);
                }
                catch (Exception)
                {
                    // 如果转换失败，返回 null
                    return null;
                }
            }
            return null;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // 此转换器只用于单向转换，ConvertBack 不实现
            throw new NotImplementedException();
        }
    }
}
