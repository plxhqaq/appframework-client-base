using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 按钮内容模板选择器：Content 是纯文本时套用统一的「超长省略 + 悬浮看全文」模板，
    /// 其它内容（StackPanel / Image / 任意控件）返回 null 交给默认渲染——
    /// 避免全局给 Button 设 ContentTemplate 时把复杂内容渲染成 ToString。
    ///
    /// 用法：按钮基础样式上设 ContentTemplateSelector，模板里的 TextBlock 用
    /// <see cref="Controls.AutoTrimTooltipBehavior"/> 实测截断后出 ToolTip；可用宽由按钮模板的
    /// 「图标 Auto + 文字 *」两列 Grid 给出，不再从按钮实际宽度反算（反算会误截正常文案）。
    /// 控件自身以本地值显式设了 ContentTemplate（如 IconButtonControl）时，
    /// ContentPresenter 优先用 ContentTemplate，本选择器不介入。
    /// </summary>
    public class StringContentTemplateSelector : DataTemplateSelector
    {
        /// <summary>纯文本内容使用的模板（由 XAML 以 StaticResource 注入）。</summary>
        public DataTemplate? StringTemplate { get; set; }

        public override DataTemplate? SelectTemplate(object item, DependencyObject container)
            => item is string && StringTemplate is not null ? StringTemplate : null;
    }
}
