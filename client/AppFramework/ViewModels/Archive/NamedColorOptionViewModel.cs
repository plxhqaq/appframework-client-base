using AppFramework.Core.Config.Model;
using AppFramework.Core.Internationalization;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 统一颜色下拉选项（数据链各处「颜色 ComboBox」共用：曲线输出色、标点/文字色、分级色/背景色、工具颜色参数）。
    /// Value 语义：
    ///   <see cref="CustomValue"/> = 「自定义...」触发项（不显示色块，命中即由宿主 setter 弹颜色选择器）；
    ///   空串 = 特殊项（「自动」/「未设置」/「跟随」，由调用方给 Display 文案，不显示色块）；
    ///   "#RRGGBB" = 色板项或当前自定义色（显示色块）。
    /// </summary>
    public sealed class NamedColorOptionViewModel
    {
        /// <summary>「自定义...」项的哨兵值：控制字符包裹，绝不会与真实色值/业务串冲突，永不写入业务模型。</summary>
        public const string CustomValue = "\u0001CUSTOM\u0001";

        /// <summary>颜色值（"#RRGGBB"；空=特殊项；<see cref="CustomValue"/>=自定义触发项）。</summary>
        public string Value { get; init; } = string.Empty;

        /// <summary>显示文本（特殊项/自定义项为本地化文案；色板项为颜色名；自定义当前色为「自定义 #RRGGBB」）。</summary>
        public string Display { get; init; } = string.Empty;

        /// <summary>是否显示色块（自定义触发项与空值特殊项不显示）。</summary>
        public bool IsColor => Value.Length > 0 && Value != CustomValue;

        /// <summary>是否「自定义...」触发项。</summary>
        public bool IsCustom => Value == CustomValue;

        /// <summary>色块显示画刷（特殊项/自定义触发项/非法色值回退透明）。</summary>
        public System.Windows.Media.Brush ColorBrush => CreateBrush(Value);

        /// <summary>
        /// 构建下拉选项列表：[可选特殊项] + [命名色板项] + [当前自定义色合成项（若不在色板内）] + [可选「自定义...」项]。
        /// </summary>
        /// <param name="specialDisplay">首个特殊项文案（自动/未设置/跟随）；空表示无特殊项。</param>
        /// <param name="palette">命名色板条目。</param>
        /// <param name="currentValue">业务模型当前色值；若为不在色板里的自定义色，追加一条可显示选中态的合成项。</param>
        /// <param name="includeCustom">是否在末尾追加「自定义...」触发项。</param>
        public static IReadOnlyList<NamedColorOptionViewModel> CreateList(
            string? specialDisplay,
            IEnumerable<ColorEntry> palette,
            string? currentValue,
            bool includeCustom)
        {
            List<NamedColorOptionViewModel> options = [];

            if (!string.IsNullOrEmpty(specialDisplay))
            {
                options.Add(new NamedColorOptionViewModel { Value = string.Empty, Display = specialDisplay });
            }

            string normalizedCurrent = ColorEntry.Normalize(currentValue);
            bool currentInPalette = false;

            foreach (ColorEntry entry in palette)
            {
                string hex = ColorEntry.Normalize(entry.HexValue);
                if (hex.Length == 0)
                {
                    continue;
                }

                options.Add(new NamedColorOptionViewModel { Value = hex, Display = entry.Name });
                if (hex == normalizedCurrent)
                {
                    currentInPalette = true;
                }
            }

            // 当前值是「不在色板里的自定义色」→ 合成一条可显示项，保证 SelectedValue 命中、色块与文本可见
            if (normalizedCurrent.Length > 0 && !currentInPalette)
            {
                options.Add(new NamedColorOptionViewModel
                {
                    Value = normalizedCurrent,
                    Display = LanguageManager.Instance["CPM_CustomColor"] + " " + normalizedCurrent,
                });
            }

            if (includeCustom)
            {
                options.Add(new NamedColorOptionViewModel { Value = CustomValue, Display = LanguageManager.Instance["CPM_Custom"] });
            }

            return options;
        }

        private static System.Windows.Media.Brush CreateBrush(string color)
        {
            if (color.Length == 0 || color == CustomValue)
            {
                return System.Windows.Media.Brushes.Transparent;
            }

            try
            {
                if (System.Windows.Media.ColorConverter.ConvertFromString(color) is System.Windows.Media.Color mediaColor)
                {
                    System.Windows.Media.SolidColorBrush brush = new(mediaColor);
                    brush.Freeze();
                    return brush;
                }
            }
            catch (FormatException)
            {
                // 非法颜色串回退透明
            }

            return System.Windows.Media.Brushes.Transparent;
        }
    }
}
