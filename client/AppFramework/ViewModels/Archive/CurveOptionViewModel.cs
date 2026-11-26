using AppFramework.Core.Internationalization;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 输入曲线键下拉选项（数据源节点绑定模块声明的数据源键）。
    /// </summary>
    public class CurveOptionViewModel
    {
        /// <summary>曲线键原始值（写入 InputKey）</summary>
        public string Value { get; init; } = string.Empty;

        /// <summary>本地化显示文本</summary>
        public string Display { get; init; } = string.Empty;

        /// <summary>模块声明的曲线默认颜色（#RRGGBB；亦用作数据源声明时的图表颜色，无声明为空串）</summary>
        public string ColorHex { get; init; } = string.Empty;

        /// <summary>按数据源键构造（显示名走模块声明的本地化资源键，缺失时回退原值）</summary>
        public static CurveOptionViewModel Create(string value, string resKey, string? colorHex = null)
        {
            string display = LanguageManager.Instance.TryGet(resKey) ?? string.Empty;
            return new CurveOptionViewModel
            {
                Value = value,
                Display = display.Length > 0 ? display : value,
                ColorHex = colorHex ?? string.Empty
            };
        }
    }
}
