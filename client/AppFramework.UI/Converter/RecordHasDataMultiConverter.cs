using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 多值转换器：[HistoryRecordId, 有数据记录 ID 集合] → 有数据指示符（"●" 有 / "" 无）。
    /// 用于历史查询列表的「有数据」列指示。
    /// </summary>
    public class RecordHasDataMultiConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is not null
                && values.Length >= 2
                && values[0] is Guid id
                && values[1] is IReadOnlySet<Guid> ids)
            {
                return ids.Contains(id) ? "●" : string.Empty;
            }

            return string.Empty;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
