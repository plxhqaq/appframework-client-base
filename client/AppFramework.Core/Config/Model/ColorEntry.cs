namespace AppFramework.Core.Config.Model
{
    /// <summary>
    /// 命名色板条目：一个可辨认的颜色名（如「纯红」）+ 一个 #RRGGBB 色值。
    /// 用户可在色板管理窗口增删改，随 <see cref="Configuration.ColorPaletteSettings"/> 持久化到 ColorPalette.json。
    /// </summary>
    public class ColorEntry
    {
        /// <summary>颜色显示名（用户可读、可编辑；下拉里靠它辨认颜色）。</summary>
        public string Name { get; set; } = string.Empty;

        /// <summary>颜色值（"#RRGGBB"）。</summary>
        public string HexValue { get; set; } = string.Empty;

        /// <summary>
        /// 把色值折算成可交换比较的规范串（大写、去空白）；非法色值返回原串小写。
        /// 用于「当前选中色是否命中色板某项」的判断，避免 #abc 与 #AABBCC 大小写差异误判。
        /// </summary>
        public string NormalizeHex()
        {
            return Normalize(HexValue);
        }

        /// <summary>规范化色值串：转 WPF 可识别的 #RRGGBB（失败回退原始串 trim）。</summary>
        public static string Normalize(string? color)
        {
            if (string.IsNullOrWhiteSpace(color))
            {
                return string.Empty;
            }

            try
            {
                if (System.Windows.Media.ColorConverter.ConvertFromString(color.Trim())
                    is System.Windows.Media.Color c)
                {
                    return string.Format("#{0:X2}{1:X2}{2:X2}", c.R, c.G, c.B);
                }
            }
            catch (FormatException)
            {
                // 非法串回退原始 trim 值
            }

            return color.Trim();
        }
    }
}
