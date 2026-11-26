using System.Collections;
using System.Globalization;

namespace AppFramework.Data.Processing.Tools.Expression
{
    /// <summary>
    /// 数学表达式内置函数库（Flee 导入类型，经 Imports.AddType 注册）。
    /// 按老程序 EditCalculateView._mathFunctions 函数表提供全部函数（调用大小写不敏感，可直接小写），
    /// 覆盖：基本数学函数、数学常量、字符串处理、类型转换、条件与逻辑、布尔与数组/集合。
    /// 数学函数内部包装 .NET <see cref="Math"/> 实现（不向 Flee 注册 Math 类型，Flee 侧仅见本函数库）；
    /// 字符串参数 null 安全；转换函数用 InvariantCulture 解析，失败返回 0。
    /// </summary>
    public static class ExpressionFunctionLibrary
    {
        #region 基本数学函数

        /// <summary>绝对值</summary>
        public static double Abs(double x) => Math.Abs(x);

        /// <summary>反余弦函数</summary>
        public static double Acos(double x) => Math.Acos(x);

        /// <summary>反正弦函数</summary>
        public static double Asin(double x) => Math.Asin(x);

        /// <summary>反正切函数</summary>
        public static double Atan(double x) => Math.Atan(x);

        /// <summary>两个参数的反正切函数（y/x 的反正切，按象限确定角度）</summary>
        public static double Atan2(double y, double x) => Math.Atan2(y, x);

        /// <summary>向上取整</summary>
        public static double Ceiling(double x) => Math.Ceiling(x);

        /// <summary>余弦函数</summary>
        public static double Cos(double x) => Math.Cos(x);

        /// <summary>双曲余弦函数</summary>
        public static double Cosh(double x) => Math.Cosh(x);

        /// <summary>指数函数</summary>
        public static double Exp(double x) => Math.Exp(x);

        /// <summary>向下取整</summary>
        public static double Floor(double x) => Math.Floor(x);

        /// <summary>自然对数</summary>
        public static double Log(double x) => Math.Log(x);

        /// <summary>指定底的对数</summary>
        public static double Log(double x, double baseValue) => Math.Log(x, baseValue);

        /// <summary>以 10 为底的对数</summary>
        public static double Log10(double x) => Math.Log10(x);

        /// <summary>最大值</summary>
        public static double Max(double x, double y) => Math.Max(x, y);

        /// <summary>最小值</summary>
        public static double Min(double x, double y) => Math.Min(x, y);

        /// <summary>幂函数（x 的 y 次幂）</summary>
        public static double Pow(double x, double y) => Math.Pow(x, y);

        /// <summary>四舍五入（取整）</summary>
        public static double Round(double x) => Math.Round(x);

        /// <summary>四舍五入（保留 digits 位小数）</summary>
        public static double Round(double x, double digits) => Math.Round(x, (int)digits);

        /// <summary>正弦函数</summary>
        public static double Sin(double x) => Math.Sin(x);

        /// <summary>双曲正弦函数</summary>
        public static double Sinh(double x) => Math.Sinh(x);

        /// <summary>平方根</summary>
        public static double Sqrt(double x) => Math.Sqrt(x);

        /// <summary>正切函数</summary>
        public static double Tan(double x) => Math.Tan(x);

        /// <summary>双曲正切函数</summary>
        public static double Tanh(double x) => Math.Tanh(x);

        /// <summary>截断小数部分</summary>
        public static double Truncate(double x) => Math.Truncate(x);

        #endregion

        #region 数学常量

        /// <summary>自然对数的底</summary>
        public static double E => Math.E;

        /// <summary>圆周率</summary>
        public static double Pi => Math.PI;

        #endregion

        #region 字符串处理函数

        /// <summary>获取字符串长度</summary>
        public static double Len(string? s) => s?.Length ?? 0;

        /// <summary>截取子字符串（从 start 起至末尾；start 越界时返回空串）</summary>
        public static string Substring(string? s, double start)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            int index = Math.Clamp((int)start, 0, s.Length);
            return s[index..];
        }

        /// <summary>截取子字符串（从 start 起取 length 个字符；自动裁剪越界范围）</summary>
        public static string Substring(string? s, double start, double length)
        {
            if (string.IsNullOrEmpty(s))
            {
                return string.Empty;
            }

            int index = Math.Clamp((int)start, 0, s.Length);
            int count = Math.Clamp((int)length, 0, s.Length - index);
            return s.Substring(index, count);
        }

        /// <summary>去除字符串首尾空白字符</summary>
        public static string Trim(string? s) => s?.Trim() ?? string.Empty;

        /// <summary>去除字符串左侧空白字符</summary>
        public static string Ltrim(string? s) => s?.TrimStart() ?? string.Empty;

        /// <summary>去除字符串右侧空白字符</summary>
        public static string Rtrim(string? s) => s?.TrimEnd() ?? string.Empty;

        /// <summary>将字符串转换为大写</summary>
        public static string Toupper(string? s) => s?.ToUpperInvariant() ?? string.Empty;

        /// <summary>将字符串转换为小写</summary>
        public static string Tolower(string? s) => s?.ToLowerInvariant() ?? string.Empty;

        #endregion

        #region 类型转换函数

        /// <summary>转换为整数（解析失败返回 0）</summary>
        public static double Toint(string? s) => int.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out int v) ? v : 0;

        /// <summary>转换为长整数（解析失败返回 0）</summary>
        public static double Tolong(string? s) => long.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out long v) ? v : 0;

        /// <summary>转换为单精度浮点数（解析失败返回 0）</summary>
        public static double Tofloat(string? s) => float.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out float v) ? v : 0;

        /// <summary>转换为双精度浮点数（解析失败返回 0）</summary>
        public static double Todouble(string? s) => double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out double v) ? v : 0;

        /// <summary>转换为高精度小数（解析失败返回 0）</summary>
        public static double Todecimal(string? s) => decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal v) ? (double)v : 0;

        /// <summary>转换为字节（解析失败返回 0）</summary>
        public static double Tobyte(string? s) => byte.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out byte v) ? v : 0;

        /// <summary>转换为字符串（数值）</summary>
        public static string Tostring(double x) => x.ToString("G", CultureInfo.InvariantCulture);

        /// <summary>转换为字符串（字符串原样返回，null 返回空串）</summary>
        public static string Tostring(string? s) => s ?? string.Empty;

        /// <summary>转换为布尔值（"true"/"false" 解析，其余为 false）</summary>
        public static bool Tobool(string? s) => bool.TryParse(s, out bool v) && v;

        /// <summary>转换为布尔值（0 为 false，非 0 为 true）</summary>
        public static bool Tobool(double x) => x != 0;

        #endregion

        #region 条件与逻辑函数

        /// <summary>条件判断（数值分支：condition 为真取 trueValue，否则取 falseValue）</summary>
        public static double Iif(bool condition, double trueValue, double falseValue) => condition ? trueValue : falseValue;

        /// <summary>条件判断（字符串分支：condition 为真取 trueValue，否则取 falseValue）</summary>
        public static string? Iif(bool condition, string? trueValue, string? falseValue) => condition ? trueValue : falseValue;

        /// <summary>返回第一个非空（NaN）的数值（a 为 NaN 时取 b）</summary>
        public static double Coalesce(double a, double b) => double.IsNaN(a) ? b : a;

        /// <summary>返回第一个非空（null）的字符串（均空时返回空串）</summary>
        public static string Coalesce(string? a, string? b) => a ?? b ?? string.Empty;

        #endregion

        #region 布尔与数组/集合函数

        /// <summary>判断表达式是否为 null</summary>
        public static bool Isnull(object? value) => value is null;

        /// <summary>获取数组或集合的元素个数（字符串取长度，null 返回 0）</summary>
        public static double Count(object? value) => value switch
        {
            null => 0,
            string s => s.Length,
            ICollection c => c.Count,
            IEnumerable e => CountEnumerable(e),
            _ => 0
        };

        /// <summary>枚举计数（非 ICollection 集合的兜底路径）</summary>
        private static double CountEnumerable(IEnumerable e)
        {
            int count = 0;
            IEnumerator enumerator = e.GetEnumerator();
            try
            {
                while (enumerator.MoveNext())
                {
                    count++;
                }
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }

            return count;
        }

        #endregion
    }
}
