using System.Collections;
using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 集合元素个数（或 int）→ UniformGrid Columns 值（上限 3，最少 1）。
    ///
    /// 用途：设备调试页实时数据/通道参数卡片区——当通道数不足 3 时，
    /// 缩减 Columns 使卡片均匀填满整行；≥3 时固定 3，多余项换行显示。
    /// 若绑定时 Collection 为 null 则返回 1（不崩布局）。
    /// </summary>
    public class ItemCountToColumnsConverter : IValueConverter
    {
        /// <summary>最大列数（默认 3，可在 XAML 中覆写）。</summary>
        public int MaxColumns { get; set; } = 3;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int count = value switch
            {
                ICollection col => col.Count,
                int n => n,
                _ => 0,
            };
            return Math.Clamp(count, 1, MaxColumns);
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
