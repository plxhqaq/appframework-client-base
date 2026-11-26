using System.Globalization;
using System.Windows;
using System.Windows.Data;
using AppFramework.UI.Controls;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// [ProgressBarEx.PercentMode, IsIndeterminate] → 百分比文字的可见性。
    /// 参数取 <c>Center</c> 或 <c>Right</c>：只有模式与请求位置一致、且不是不定量（无有意义百分比）时才显示。
    ///
    /// 为什么用多值绑定而不是 ControlTemplate.Triggers：模板元素上的 Binding 属于本地值，
    /// 优先级高于模板触发器，用触发器去改这些 Visibility 根本不会生效 —— 所以门禁全部走转换器。
    /// Center/Right 互斥 ⇒ 同一时刻只有一处显示百分比。
    /// </summary>
    public class ProgressBarPercentModeToVisibilityConverter : IMultiValueConverter
    {
        public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
        {
            if (values is not { Length: >= 2 } || values[0] is not ProgressPercentMode mode || values[1] is not bool indeterminate)
            {
                return Visibility.Collapsed;
            }

            bool requested = (parameter as string) switch
            {
                "Right" => mode == ProgressPercentMode.Right,
                _ => mode == ProgressPercentMode.Center,
            };

            return requested && !indeterminate ? Visibility.Visible : Visibility.Collapsed;
        }

        public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
