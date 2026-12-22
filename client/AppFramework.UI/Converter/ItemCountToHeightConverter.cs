using System.Collections;
using System.Globalization;
using System.Windows.Data;

namespace AppFramework.UI.Converter
{
    /// <summary>
    /// 菜单项集合 → 子菜单容器展开高度（项数 × 每项占位 44 + 上下内边距 8 像素）。
    /// 供侧栏菜单组展开/收起的高度动画作为基值使用（收起时动画到 0，展开时回到此基值）。
    /// 【跨文件耦合】每项占位 = 项高 40 + 项间间隙 4，后者来自 LeafMenuItemButtonStyle 的
    /// Margin="0,2"（Themes/Controls/SideBarStyles.xaml）：容器带 ClipToBounds，高度少算就会裁掉
    /// 最后一项，改任一处必须同步改另一处。
    /// </summary>
    public class ItemCountToHeightConverter : IValueConverter
    {
        private const double ItemHeight = 40;

        /// <summary>项与项之间的垂直间隙（与样式侧 Margin="0,2" 对应：上下各 2）。</summary>
        private const double ItemVerticalGap = 4;

        private const double VerticalPadding = 8;

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            int count = value is ICollection collection ? collection.Count : 0;
            return count * (ItemHeight + ItemVerticalGap) + VerticalPadding;
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
