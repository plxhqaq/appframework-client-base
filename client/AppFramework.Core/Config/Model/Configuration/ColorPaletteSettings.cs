using AppFramework.Core.Config.Interface;
using AppFramework.Core.Internationalization;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 统一命名色板配置：数据链各处「颜色下拉」共用的预设色集合，持久化到 ColorPalette.json。
    /// 用户可在色板管理窗口增删改（<see cref="ColorEntry"/>），程序首次读取时以内置默认色板（含纯色系）初始化。
    /// </summary>
    [ConfigFile("ColorPalette")]
    public class ColorPaletteSettings : IConfigItem
    {
        /// <summary>配置结构版本号（新增字段时递增，加载时据此走迁移链）。</summary>
        public int Version { get; set; } = 1;

        /// <summary>命名色板条目（顺序即下拉里的显示顺序）。</summary>
        public List<ColorEntry> Colors { get; set; } = [];

        /// <summary>
        /// 内置默认色板：纯色系 + 常用中间色，名称走 CPM_* 本地化键（缺失回退键名）。
        /// 色值与旧硬编码色板保持一致，另补齐纯红/纯绿/纯蓝/纯黄/品红/青/白等纯色。
        /// </summary>
        public static List<ColorEntry> GetDefaultColors()
        {
            ILanguageProvider lang = LanguageManager.Instance;
            return
            [
                new ColorEntry { Name = lang["CPM_PureRed"], HexValue = "#FF0000" },
                new ColorEntry { Name = lang["CPM_PureGreen"], HexValue = "#00FF00" },
                new ColorEntry { Name = lang["CPM_PureBlue"], HexValue = "#0000FF" },
                new ColorEntry { Name = lang["CPM_PureYellow"], HexValue = "#FFFF00" },
                new ColorEntry { Name = lang["CPM_Magenta"], HexValue = "#FF00FF" },
                new ColorEntry { Name = lang["CPM_Cyan"], HexValue = "#00FFFF" },
                new ColorEntry { Name = lang["CPM_Black"], HexValue = "#000000" },
                new ColorEntry { Name = lang["CPM_White"], HexValue = "#FFFFFF" },
                new ColorEntry { Name = lang["CPM_BrightRed"], HexValue = "#E74C3C" },
                new ColorEntry { Name = lang["CPM_DarkRed"], HexValue = "#C0392B" },
                new ColorEntry { Name = lang["CPM_Orange"], HexValue = "#E67E22" },
                new ColorEntry { Name = lang["CPM_GoldenYellow"], HexValue = "#F1C40F" },
                new ColorEntry { Name = lang["CPM_GrassGreen"], HexValue = "#2ECC71" },
                new ColorEntry { Name = lang["CPM_Teal"], HexValue = "#1ABC9C" },
                new ColorEntry { Name = lang["CPM_DarkTeal"], HexValue = "#16A085" },
                new ColorEntry { Name = lang["CPM_SkyBlue"], HexValue = "#3498DB" },
                new ColorEntry { Name = lang["CPM_Purple"], HexValue = "#9B59B6" },
                new ColorEntry { Name = lang["CPM_LightGray"], HexValue = "#95A5A6" },
                new ColorEntry { Name = lang["CPM_DarkBlueGray"], HexValue = "#34495E" },
            ];
        }

        /// <summary>恢复为内置默认色板。</summary>
        public void ResetToDefault()
        {
            Colors = GetDefaultColors();
        }
    }
}
