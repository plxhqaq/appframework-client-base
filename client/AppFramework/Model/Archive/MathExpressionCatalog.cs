using System.Windows.Input;
using AppFramework.Data.Processing.Tools.Expression;
using Clipboard = System.Windows.Clipboard;

namespace AppFramework.Model.Archive
{
    /// <summary>
    /// 数学表达式函数目录（编辑器函数说明面板数据源）。
    /// 函数清单由 <see cref="ExpressionFunctionCatalog.Functions"/> 驱动（小写名，与运行时函数库一致，
    /// Flee 调用大小写不敏感）；本地字典提供调用签名与中英文说明；行尾"复制"按钮直接复制函数名。
    /// </summary>
    public static class MathExpressionCatalog
    {
        /// <summary>
        /// 目录条目：函数名（复制用）与当前语言显示文本。
        /// </summary>
        public sealed class CatalogEntry
        {
            /// <summary>小写函数名（复制按钮直接复制此值）</summary>
            public string Name { get; }

            /// <summary>当前语言显示文本（"签名 — 说明"）</summary>
            public string Display { get; }

            public CatalogEntry(string name, string display)
            {
                Name = name;
                Display = display;
            }
        }

        /// <summary>函数详细元数据（调用签名 + 中英文说明）</summary>
        private sealed record FunctionDetail(string Signature, string DescriptionZh, string DescriptionEn);

        /// <summary>函数名（小写）→ 详细元数据（覆盖函数目录全部条目）</summary>
        private static readonly Dictionary<string, FunctionDetail> Details = new(StringComparer.OrdinalIgnoreCase)
        {
            // 基本数学函数
            ["abs"] = new("abs(x)", "绝对值", "Absolute value"),
            ["acos"] = new("acos(x)", "反余弦函数", "Arccosine"),
            ["asin"] = new("asin(x)", "反正弦函数", "Arcsine"),
            ["atan"] = new("atan(x)", "反正切函数", "Arctangent"),
            ["atan2"] = new("atan2(y, x)", "两个参数的反正切函数", "Arctangent of y/x"),
            ["ceiling"] = new("ceiling(x)", "向上取整", "Smallest integer >= x"),
            ["cos"] = new("cos(x)", "余弦函数", "Cosine"),
            ["cosh"] = new("cosh(x)", "双曲余弦函数", "Hyperbolic cosine"),
            ["exp"] = new("exp(x)", "指数函数（e 的幂）", "Exponential (e raised to x)"),
            ["floor"] = new("floor(x)", "向下取整", "Largest integer <= x"),
            ["log"] = new("log(x) / log(x, base)", "自然对数（可指定底）", "Natural logarithm (optional base)"),
            ["log10"] = new("log10(x)", "以 10 为底的对数", "Base-10 logarithm"),
            ["max"] = new("max(a, b)", "最大值", "Maximum of two values"),
            ["min"] = new("min(a, b)", "最小值", "Minimum of two values"),
            ["pow"] = new("pow(x, y)", "幂函数（x 的 y 次方）", "x raised to power y"),
            ["round"] = new("round(x) / round(x, digits)", "四舍五入（可指定小数位）", "Round to nearest (optional digits)"),
            ["sin"] = new("sin(x)", "正弦函数", "Sine"),
            ["sinh"] = new("sinh(x)", "双曲正弦函数", "Hyperbolic sine"),
            ["sqrt"] = new("sqrt(x)", "平方根", "Square root"),
            ["tan"] = new("tan(x)", "正切函数", "Tangent"),
            ["tanh"] = new("tanh(x)", "双曲正切函数", "Hyperbolic tangent"),
            ["truncate"] = new("truncate(x)", "截断小数部分", "Truncates fractional part"),

            // 数学常量
            ["e"] = new("e", "自然对数的底", "Euler's number"),
            ["pi"] = new("pi", "圆周率", "Pi"),

            // 字符串处理函数
            ["len"] = new("len(s)", "获取字符串长度", "String length"),
            ["substring"] = new("substring(s, start) / substring(s, start, len)", "截取子字符串", "Substring"),
            ["trim"] = new("trim(s)", "去除字符串首尾空白字符", "Trim whitespace"),
            ["ltrim"] = new("ltrim(s)", "去除字符串左侧空白字符", "Trim leading whitespace"),
            ["rtrim"] = new("rtrim(s)", "去除字符串右侧空白字符", "Trim trailing whitespace"),
            ["toupper"] = new("toupper(s)", "将字符串转换为大写", "To uppercase"),
            ["tolower"] = new("tolower(s)", "将字符串转换为小写", "To lowercase"),

            // 类型转换函数
            ["toint"] = new("toint(s)", "转换为整数（失败返回 0）", "To integer (0 on failure)"),
            ["tolong"] = new("tolong(s)", "转换为长整数（失败返回 0）", "To long (0 on failure)"),
            ["tofloat"] = new("tofloat(s)", "转换为单精度浮点数（失败返回 0）", "To float (0 on failure)"),
            ["todouble"] = new("todouble(s)", "转换为双精度浮点数（失败返回 0）", "To double (0 on failure)"),
            ["todecimal"] = new("todecimal(s)", "转换为高精度小数（失败返回 0）", "To decimal (0 on failure)"),
            ["tostring"] = new("tostring(x)", "转换为字符串", "To string"),
            ["tobool"] = new("tobool(x)", "转换为布尔值", "To boolean"),
            ["tobyte"] = new("tobyte(s)", "转换为字节（失败返回 0）", "To byte (0 on failure)"),

            // 条件与逻辑函数
            ["if"] = new("if(cond, a, b)", "条件判断（支持短路求值）", "Conditional (short-circuit)"),
            ["iif"] = new("iif(cond, a, b)", "条件判断（分支均已求值）", "Conditional (both branches evaluated)"),
            ["coalesce"] = new("coalesce(a, b)", "返回第一个非空（null/NaN）的值", "First non-null value"),
            ["isnull"] = new("isnull(x)", "判断表达式是否为 null", "Is null"),

            // 布尔与数组/集合函数
            ["in"] = new("x in (a, b, c)", "判断值是否在指定的集合或数组中（原生运算符）", "Value in collection (operator)"),
            ["count"] = new("count(x)", "获取数组或集合的元素个数", "Element count of array/collection")
        };

        /// <summary>
        /// 当前语言的目录条目（函数目录驱动；语言切换后重新取值生效）。
        /// </summary>
        public static IReadOnlyList<CatalogEntry> CurrentEntries
        {
            get
            {
                bool isChinese = System.Globalization.CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "zh";
                return ExpressionFunctionCatalog.Functions
                    .Select(f =>
                    {
                        FunctionDetail detail = Details.TryGetValue(f.Name, out FunctionDetail? d)
                            ? d
                            : new FunctionDetail($"{f.Name}(x)", f.Name, f.Name);
                        string description = isChinese ? detail.DescriptionZh : detail.DescriptionEn;
                        return new CatalogEntry(f.Name, $"{detail.Signature} — {description}");
                    })
                    .ToList();
            }
        }

        /// <summary>复制函数名命令（写入剪贴板；剪贴板异常静默忽略）</summary>
        public static ICommand CopyCommand { get; } = new CopyNameCommand();

        /// <summary>函数名复制命令实现（参数为函数名文本或目录条目）</summary>
        private sealed class CopyNameCommand : ICommand
        {
            public event EventHandler? CanExecuteChanged
            {
                add { }
                remove { }
            }

            public bool CanExecute(object? parameter) => parameter is string or CatalogEntry;

            public void Execute(object? parameter)
            {
                string? name = parameter switch
                {
                    CatalogEntry entry => entry.Name,
                    string text => text,
                    _ => null
                };
                if (string.IsNullOrEmpty(name))
                {
                    return;
                }

                try
                {
                    Clipboard.SetText(name);
                }
                catch
                {
                    // 剪贴板被占用等异常静默忽略（复制为辅助功能，不影响编辑）
                }
            }
        }
    }
}
