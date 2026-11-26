using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 紧凑分段页签控件（专用）：顶部为等宽「分段轨道」，点选切换、内容区淡入。
    /// 相较通用 TabControl 只多一项能力 <see cref="ShowTabStrip"/>——当只有一种解锁方式时置 false，
    /// 隐藏页签条、直接呈现该页（避免只有一个页签的空旷切换栏）。
    /// 外观由 Themes/Controls/AntSegmentTabs.xaml 的默认样式定义（位于 App 合并的 Themes 下，随动画开关重挂）。
    /// </summary>
    public class SegmentTabControl : TabControl
    {
        static SegmentTabControl()
        {
            DefaultStyleKeyProperty.OverrideMetadata(
                typeof(SegmentTabControl), new FrameworkPropertyMetadata(typeof(SegmentTabControl)));
        }

        public static readonly DependencyProperty ShowTabStripProperty = DependencyProperty.Register(
            nameof(ShowTabStrip), typeof(bool), typeof(SegmentTabControl), new PropertyMetadata(true));

        /// <summary>是否显示顶部分段页签条；仅一种方式时置 false 隐藏。</summary>
        public bool ShowTabStrip
        {
            get { return (bool)GetValue(ShowTabStripProperty); }
            set { SetValue(ShowTabStripProperty, value); }
        }
    }
}
