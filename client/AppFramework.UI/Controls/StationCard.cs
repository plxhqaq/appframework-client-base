using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 工位卡：工位名 + 状态区 + 工位内容。只统一外框与标题行，卡内布局仍由各工位视图决定。
    ///
    /// 继承 <see cref="ContentControl"/> 而不是 UserControl：正文直接写成子元素（Content），
    /// 调用页里的 x:Name 仍注册在页面命名域，代码后台可正常引用；若走自定义的 Body 依赖属性槽位，
    /// WPF 标记编译器会把名字注册到另一命名域并报 MC3093，工位页里的图表/状态文本无法再命名。
    ///
    /// 默认模板在 App.xaml 以隐式样式提供（同 LabeledField 的做法）；Title 与 Status 都为空时
    /// 标题行自动收起，正文占满卡片。布局规范见 docs/wpf-ui-layout-spec.md §4。
    /// </summary>
    public class StationCard : ContentControl
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(StationCard), new PropertyMetadata(null));

        /// <summary>标题行左侧文案（工位名）；为空且无 Status 时标题行收起。</summary>
        public string? Title
        {
            get => (string?)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public static readonly DependencyProperty StatusProperty = DependencyProperty.Register(
            nameof(Status), typeof(object), typeof(StationCard), new PropertyMetadata(null));

        /// <summary>右侧状态槽位（运行/待机/报警文案或徽标）。</summary>
        public object? Status
        {
            get => GetValue(StatusProperty);
            set => SetValue(StatusProperty, value);
        }
    }
}
