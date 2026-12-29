// ============================================================================
//  文件：IoIndicator.cs
//  说明：通用 IO 状态指示灯瓦片：大圆灯 + 端子号 + 功能描述（描述可空，空则整行收起）。
//        灯色走框架语义画刷：得电=SuccessBrush，熄灭=SplitBrush；深浅主题自动跟随。
//        默认模板在 App.xaml 以隐式样式提供（与 LabeledField 同一做法），
//        各模块经 ItemsControl + UniformGrid 铺排即可复用，不再自绘灯。
// ============================================================================

using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>IO 端子状态灯：Terminal 端子号（如 SI1/SO8）、Description 功能描述、IsOn 是否得电。</summary>
    public class IoIndicator : Control
    {
        static IoIndicator()
        {
            DefaultStyleKeyProperty.OverrideMetadata(typeof(IoIndicator),
                new FrameworkPropertyMetadata(typeof(IoIndicator)));
        }

        public static readonly DependencyProperty TerminalProperty = DependencyProperty.Register(
            nameof(Terminal), typeof(object), typeof(IoIndicator), new PropertyMetadata(null));

        /// <summary>端子号文本（通常为 SI/SO 编号，不本地化）。</summary>
        public object Terminal
        {
            get => GetValue(TerminalProperty);
            set => SetValue(TerminalProperty, value);
        }

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description), typeof(object), typeof(IoIndicator), new PropertyMetadata(null));

        /// <summary>功能描述（如「伺服使能」）；空或 null 时描述行自动收起。</summary>
        public object Description
        {
            get => GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
            nameof(IsOn), typeof(bool), typeof(IoIndicator), new PropertyMetadata(false));

        /// <summary>是否得电（点亮）。</summary>
        public bool IsOn
        {
            get => (bool)GetValue(IsOnProperty);
            set => SetValue(IsOnProperty, value);
        }
    }
}
