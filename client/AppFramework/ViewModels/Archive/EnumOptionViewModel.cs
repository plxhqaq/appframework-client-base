using AppFramework.Core.Internationalization;

namespace AppFramework.ViewModels.Archive
{
    /// <summary>
    /// 枚举参数选项（值 + 本地化显示；无对应资源时回退显示原始值）。
    /// </summary>
    public class EnumOptionViewModel
    {
        /// <summary>选项值（写入 Parameters 的原始字符串）</summary>
        public string Value { get; init; } = string.Empty;

        /// <summary>本地化显示文本</summary>
        public string Display { get; init; } = string.Empty;

        /// <summary>按选项值构造（显示名走 ARC_Option_* 资源）</summary>
        public static EnumOptionViewModel Create(string value) => Create(string.Empty, value);

        /// <summary>
        /// 按描述符选项构造：优先查参数作用域键 <c>ARC_Option_{paramKey}_{value}</c>，
        /// 缺失时回退全局键 <c>ARC_Option_{value}</c>，再缺失回退原始值。
        /// 作用域键用于消解同名枚举值在不同参数下的语义冲突（如 Offset 在“校正方式”与“上下限方式”含义不同）。
        /// </summary>
        public static EnumOptionViewModel Create(string paramKey, string value)
        {
            string display = paramKey.Length > 0
                ? LanguageManager.Instance.TryGet($"ARC_Option_{paramKey}_{value}") ?? string.Empty
                : string.Empty;
            if (display.Length == 0)
            {
                display = LanguageManager.Instance.TryGet($"ARC_Option_{value}") ?? string.Empty;
            }

            return new EnumOptionViewModel
            {
                Value = value,
                Display = display.Length > 0 ? display : value
            };
        }
    }
}
