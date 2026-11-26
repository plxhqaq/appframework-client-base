using System.Collections.Concurrent;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// ASCII 输入清洗：挂在「只允许英文字母 / 数字 / 半角符号」的输入框上（数据链的范围框、表达式框与变量名框）。
    /// 键入、Ctrl+V 粘贴、拖放、IME 提交四条路径产生的文本变化一律归一化后再剔除非法字符。
    /// <c>Filter=True</c> 同时禁用本控件的输入法（IME），锁定为英文直接录入：既从源头阻止中文组合，
    /// 也规避多行/换行 TextBox 在中文 IME「组合期」向文本求距离时抛出的
    /// <c>ArgumentException（请求的距离在关联文档的内容之外）</c>。
    /// </summary>
    /// <remarks>
    /// 用法：&lt;TextBox controls:AsciiInput.Filter="True"
    ///                 controls:AsciiInput.StripPattern="{x:Static controls:AsciiInput.RangeStripPattern}" /&gt;
    /// 为什么只挂 TextChanged 一条：它是唯一同时能覆盖键入 / 粘贴 / 拖放 / IME 组合完成的单点；
    ///   PreviewTextInput + 粘贴钩子两套语义（拒绝键入 vs 回写清洗）叠加后光标位置很难处理正确。
    /// 三道防回环护栏（缺一不可，绑定多为 UpdateSourceTrigger=PropertyChanged，多余回写会再触发一次全图语义重推断）：
    ///   1. 焦点门控 —— 只有用户正在本框编辑时才清洗，档案装载 / 绑定初始化 / 外部写值不被静默改写；
    ///   2. 抑制标志 —— 回写期间置位，避免 TextChanged 自己再进自己；
    ///   3. 幂等早退 —— 清洗结果与原值相同则完全不回写。
    /// 适用边界：只做「字符集白名单」级别的清洗，不理解字段语义（不会补括号、不会调上下界顺序）；
    ///           字符串参数、名称、文件路径等需要输入中文的框不要挂本属性。
    /// </remarks>
    public static class AsciiInput
    {
        /// <summary>
        /// 区间范围串（形如 "[0,5];[1,2]"）的剔除正则：只留数字、小数点、逗号、分号、圆/方括号、正负号与空格。
        /// </summary>
        public const string RangeStripPattern = @"[^0-9.,;()\[\]\-+ ]";

        /// <summary>
        /// 标识符（表达式变量名）的剔除正则：只留英文字母、数字与下划线（Flee 变量名合法字符集）。
        /// </summary>
        public const string IdentifierStripPattern = @"[^A-Za-z0-9_]";

        /// <summary>置为 True 后，本输入框在用户编辑时自动剔除非法字符并把全角转半角。</summary>
        public static readonly DependencyProperty FilterProperty = DependencyProperty.RegisterAttached(
            "Filter", typeof(bool), typeof(AsciiInput), new PropertyMetadata(false, OnFilterChanged));

        /// <summary>
        /// 归一化之后再执行的一层剔除正则（匹配到的字符被删除），留空表示不额外剔除。
        /// 范围框用 <see cref="RangeStripPattern"/>；变量名框用 <see cref="IdentifierStripPattern"/>；表达式框不设置（保留全部半角符号）。
        /// </summary>
        public static readonly DependencyProperty StripPatternProperty = DependencyProperty.RegisterAttached(
            "StripPattern", typeof(string), typeof(AsciiInput), new PropertyMetadata(string.Empty));

        public static void SetFilter(DependencyObject element, bool value) => element.SetValue(FilterProperty, value);

        public static bool GetFilter(DependencyObject element) => (bool)element.GetValue(FilterProperty);

        public static void SetStripPattern(DependencyObject element, string value) => element.SetValue(StripPatternProperty, value);

        public static string GetStripPattern(DependencyObject element) => (string)element.GetValue(StripPatternProperty);

        // 同一次输入清洗的回写会再次进入 TextChanged（WPF 复用同一控件实例），置位期间直接放行避免递归
        [ThreadStatic]
        private static bool _sanitizing;

        // 剔除正则按模式串缓存（模式取自 XAML，取值集合极小且固定，Compiled 只做一次）
        private static readonly ConcurrentDictionary<string, Regex?> _stripRegexes = new();

        private static void OnFilterChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBox owner)
            {
                return;
            }

            // 先减后加：静态方法委托按「方法 + 目标」相等，重复赋值也只挂一份；关成 False 时确实摘掉
            owner.TextChanged -= OnTextChanged;
            // ASCII 专用框：禁用输入法锁英文（True 时），关闭时恢复系统默认输入法（False）
            InputMethod.SetIsInputMethodEnabled(owner, !Equals(e.NewValue, true));
            if (Equals(e.NewValue, true))
            {
                owner.TextChanged += OnTextChanged;
            }
        }

        private static void OnTextChanged(object sender, TextChangedEventArgs e)
        {
            if (_sanitizing || e.Source is not TextBox owner || !owner.IsKeyboardFocused)
            {
                return;
            }

            string text = owner.Text;
            string cleaned = Sanitize(text, GetStripPattern(owner));
            if (string.Equals(cleaned, text, StringComparison.Ordinal))
            {
                return;
            }

            // 光标/选区按「被删掉的左侧字符数」回退，否则每次粘贴后光标都会跳到末尾
            int caret = owner.CaretIndex;
            int selectionStart = owner.SelectionStart;
            int selectionLength = owner.SelectionLength;
            int droppedBeforeCaret = CountDropped(text, caret, GetStripPattern(owner));

            _sanitizing = true;
            try
            {
                owner.Text = cleaned;
            }
            finally
            {
                _sanitizing = false;
            }

            if (selectionLength > 0)
            {
                owner.SelectionStart = Math.Min(selectionStart, cleaned.Length);
                owner.SelectionLength = Math.Max(0, Math.Min(selectionLength, cleaned.Length - owner.SelectionStart));
            }
            else
            {
                owner.CaretIndex = Math.Clamp(caret - droppedBeforeCaret, 0, cleaned.Length);
            }
        }

        /// <summary>
        /// 清洗文本：全角与中文标点归一化为半角 → 剔除非「英文字母/数字/半角可打印符号」字符 → 按剔除正则再滤一层。
        /// 纯函数（不依赖 WPF），供范围编辑器等处复用。
        /// </summary>
        public static string Sanitize(string? text, string? stripPattern = null)
        {
            if (string.IsNullOrEmpty(text))
            {
                return string.Empty;
            }

            string normalized = Normalize(text);
            Regex? strip = ResolveStripRegex(stripPattern);
            return strip is null ? normalized : strip.Replace(normalized, string.Empty);
        }

        /// <summary>归一化 + 剔除后，统计 [0, caretIndex) 区间内被删掉的字符数（用于还原光标）。</summary>
        private static int CountDropped(string text, int caretIndex, string? stripPattern)
        {
            caretIndex = Math.Min(caretIndex, text.Length);
            int kept = Sanitize(text[..caretIndex], stripPattern).Length;
            return caretIndex - kept;
        }

        /// <summary>
        /// 全角 → 半角 + 中文标点显式映射 + 丢弃控制字符。
        /// 全程无需变更时返回原串（避免每次按键都新分配一个字符串）。
        /// </summary>
        private static string Normalize(string text)
        {
            bool dirty = false;
            for (int i = 0; i < text.Length; i++)
            {
                if (!IsKeepable(text[i]))
                {
                    dirty = true;
                    break;
                }
            }

            if (!dirty)
            {
                return text;
            }

            StringBuilder builder = new(text.Length);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                if (IsKeepable(c))
                {
                    builder.Append(c);
                    continue;
                }

                string? mapped = Map(c);
                if (mapped is not null)
                {
                    builder.Append(mapped);
                }
            }

            return builder.ToString();
        }

        /// <summary>已是「半角可打印且非控制字符」的字符直接放行（全角区间的字符必定落不进来）。</summary>
        private static bool IsKeepable(char c) => c is >= ' ' and <= '~';

        /// <summary>
        /// 单字符映射：返回 null 表示该字符应被丢弃。
        /// U+FF01~U+FF5E（全角数字/字母/标点，含 ，；：？！（）【】－．～）整体减半角偏移即可覆盖；
        /// 这里只列该区间之外的中文标点与排版符号。
        /// </summary>
        private static string? Map(char c)
        {
            if (c is >= '\uFF01' and <= '\uFF5E')
            {
                return ((char)(c - 0xFEE0)).ToString();
            }

            return c switch
            {
                '\u3000' or '\u00A0' => " ",                 // 全角空格 / 不换行空格
                '\u3001' => ",",                             // 顿号
                '\u3002' => ".",                             // 句号
                '\u300C' or '\u300D' or '\u300E' or '\u300F' => "'", // 引号类直角括号
                '\u3008' or '\u300A' => "<",                 // 单/双书名号前括
                '\u3009' or '\u300B' => ">",                 // 单/双书名号后括
                '\u3010' => "[",                             // 方头括号【
                '\u3011' => "]",                             // 方头括号】
                '\u2018' or '\u2019' or '\u201B' => "'",     // 弯单引号
                '\u201C' or '\u201D' => "\u0022",            // 弯双引号
                '\u2013' or '\u2014' or '\u2015' => "-",     // 短/长破折号
                '\u00D7' => "x",                             // 乘号
                '\u2026' => "...",                           // 省略号
                _ => null,
            };
        }

        private static Regex? ResolveStripRegex(string? pattern)
        {
            if (string.IsNullOrWhiteSpace(pattern))
            {
                return null;
            }

            // 模式串写坏时（非法正则）按「不额外剔除」处理：输入框仍能用，不至于因可选属性炸掉整页
            return _stripRegexes.GetOrAdd(pattern, static p =>
            {
                try
                {
                    return new Regex(p, RegexOptions.Compiled | RegexOptions.CultureInvariant);
                }
                catch (ArgumentException)
                {
                    return null;
                }
            });
        }
    }
}
