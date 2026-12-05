using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 无页签设置页骨架：顶部 76px 操作区（Bottom 1px 分割线）+ 正文（Content）+ 可选页脚。
    /// 分割线与页签版页面同一基线，页面不再自写页头与分隔线。
    /// 继承 ContentControl 而非 UserControl：正文/顶部/页脚中的 x:Name 才能留在页面命名域。
    /// </summary>
    public class SettingsPageShell : ContentControl
    {
        static SettingsPageShell()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(SettingsPageShell),
                new FrameworkPropertyMetadata(typeof(SettingsPageShell)));
        }

        public static readonly DependencyProperty TopProperty = DependencyProperty.Register(
            nameof(Top), typeof(object), typeof(SettingsPageShell), new PropertyMetadata(null));

        /// <summary>顶部固定区内容（工具栏 / 操作按钮），垂直居中显示。</summary>
        public object? Top
        {
            get => GetValue(TopProperty);
            set => SetValue(TopProperty, value);
        }

        public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
            nameof(Footer), typeof(object), typeof(SettingsPageShell), new PropertyMetadata(null));

        /// <summary>页脚内容（通常为 SettingsActionBar）；为空时整行塌陷。</summary>
        public object? Footer
        {
            get => GetValue(FooterProperty);
            set => SetValue(FooterProperty, value);
        }
    }
}
