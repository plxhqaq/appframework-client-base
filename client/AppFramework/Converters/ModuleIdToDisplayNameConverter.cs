using System.Globalization;
using System.Windows.Data;

namespace AppFramework.Converters
{
    /// <summary>
    /// 历史记录表格「测试类型」列：把行实体的 ModuleId 解析为模块本地化显示名。
    /// 输入：[0]=ModuleId（string）、[1]=DataContext.ModuleDisplayNames（IReadOnlyDictionary&lt;string,string&gt;，VM 整体替换实例触发重算）；
    /// 字典未命中（模块未注册或字典尚未加载）时原样回显 ModuleId，空值返回空串。
    /// </summary>
    public sealed class ModuleIdToDisplayNameConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values.Length < 2 || values[0] is not string moduleId || string.IsNullOrEmpty(moduleId))
            {
                return string.Empty;
            }

            if (values[1] is IReadOnlyDictionary<string, string> displayNames
                && displayNames.TryGetValue(moduleId, out string? displayName))
            {
                return displayName;
            }

            return moduleId;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            => throw new NotSupportedException();
    }
}
