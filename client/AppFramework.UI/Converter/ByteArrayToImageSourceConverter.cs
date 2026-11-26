using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media.Imaging;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// PNG 字节数组 → BitmapImage 转换器（OnLoad 缓存 + Freeze，UI 跨线程安全；
    /// 无数据或解码失败时返回 null）。用于历史记录预览的截图显示。
    /// </summary>
    public class ByteArrayToImageSourceConverter : IValueConverter
    {
        public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            if (value is not byte[] { Length: > 0 } bytes)
            {
                return null;
            }

            try
            {
                BitmapImage image = new();
                using MemoryStream stream = new(bytes);
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (Exception)
            {
                // 截图数据损坏时返回 null，不阻塞预览面板其他内容
                return null;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            // 此转换器只用于单向转换，ConvertBack 不实现
            throw new NotImplementedException();
        }
    }
}
