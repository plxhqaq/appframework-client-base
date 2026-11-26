namespace AppFramework.Data.Processing.Tools.Expression
{
    /// <summary>
    /// 表达式函数分类（用于函数说明目录分组展示）
    /// </summary>
    public enum ExpressionFunctionCategory
    {
        /// <summary>基本数学函数</summary>
        Math,

        /// <summary>数学常量</summary>
        Constant,

        /// <summary>字符串处理函数</summary>
        String,

        /// <summary>类型转换函数</summary>
        Conversion,

        /// <summary>条件与逻辑函数</summary>
        Condition,

        /// <summary>布尔与数组/集合函数</summary>
        Collection
    }

    /// <summary>
    /// 表达式函数元数据目录（名称 + 分类的唯一事实源）。
    /// 覆盖老程序 EditCalculateView._mathFunctions 的全部函数（小写名），
    /// 另含 Flee 原生运算符/语句 `in` 与 `if`；供表达式静态分析器与 UI 函数说明目录共用。
    /// </summary>
    public static class ExpressionFunctionCatalog
    {
        /// <summary>
        /// 全部函数（小写名 + 分类，按老程序函数表顺序）
        /// </summary>
        public static IReadOnlyList<(string Name, ExpressionFunctionCategory Category)> Functions { get; } =
        [
            // 基本数学函数
            ("abs", ExpressionFunctionCategory.Math),
            ("acos", ExpressionFunctionCategory.Math),
            ("asin", ExpressionFunctionCategory.Math),
            ("atan", ExpressionFunctionCategory.Math),
            ("atan2", ExpressionFunctionCategory.Math),
            ("ceiling", ExpressionFunctionCategory.Math),
            ("cos", ExpressionFunctionCategory.Math),
            ("cosh", ExpressionFunctionCategory.Math),
            ("exp", ExpressionFunctionCategory.Math),
            ("floor", ExpressionFunctionCategory.Math),
            ("log", ExpressionFunctionCategory.Math),
            ("log10", ExpressionFunctionCategory.Math),
            ("max", ExpressionFunctionCategory.Math),
            ("min", ExpressionFunctionCategory.Math),
            ("pow", ExpressionFunctionCategory.Math),
            ("round", ExpressionFunctionCategory.Math),
            ("sin", ExpressionFunctionCategory.Math),
            ("sinh", ExpressionFunctionCategory.Math),
            ("sqrt", ExpressionFunctionCategory.Math),
            ("tan", ExpressionFunctionCategory.Math),
            ("tanh", ExpressionFunctionCategory.Math),
            ("truncate", ExpressionFunctionCategory.Math),

            // 数学常量
            ("e", ExpressionFunctionCategory.Constant),
            ("pi", ExpressionFunctionCategory.Constant),

            // 字符串处理函数
            ("len", ExpressionFunctionCategory.String),
            ("substring", ExpressionFunctionCategory.String),
            ("trim", ExpressionFunctionCategory.String),
            ("ltrim", ExpressionFunctionCategory.String),
            ("rtrim", ExpressionFunctionCategory.String),
            ("toupper", ExpressionFunctionCategory.String),
            ("tolower", ExpressionFunctionCategory.String),

            // 类型转换函数
            ("toint", ExpressionFunctionCategory.Conversion),
            ("tolong", ExpressionFunctionCategory.Conversion),
            ("tofloat", ExpressionFunctionCategory.Conversion),
            ("todouble", ExpressionFunctionCategory.Conversion),
            ("todecimal", ExpressionFunctionCategory.Conversion),
            ("tostring", ExpressionFunctionCategory.Conversion),
            ("tobool", ExpressionFunctionCategory.Conversion),
            ("tobyte", ExpressionFunctionCategory.Conversion),

            // 条件与逻辑函数
            ("if", ExpressionFunctionCategory.Condition),
            ("iif", ExpressionFunctionCategory.Condition),
            ("coalesce", ExpressionFunctionCategory.Condition),

            // 布尔与数组/集合函数（isnull 为条件/空值语义，归条件类）
            ("isnull", ExpressionFunctionCategory.Condition),
            ("in", ExpressionFunctionCategory.Collection),
            ("count", ExpressionFunctionCategory.Collection)
        ];
    }
}
