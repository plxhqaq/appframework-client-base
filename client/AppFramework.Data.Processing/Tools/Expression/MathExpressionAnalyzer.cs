using System.Text.RegularExpressions;
using AppFramework.Data.Processing.Models;

namespace AppFramework.Data.Processing.Tools.Expression
{
    /// <summary>
    /// 表达式变量描述（静态分析与运行时求值共用）：名称 + 上游输出类型 + 取值轴
    /// （"X"/"Y"；非曲线变量为 null。曲线变量在表达式含数组操作时自动按数组注入）。
    /// </summary>
    public sealed record ExpressionVariable(string Name, DataKind Kind, string? Axis);

    /// <summary>
    /// 表达式静态分析结果：输出类型（None = 无法确定/表达式为空）与错误列表。
    /// </summary>
    public sealed record ExpressionAnalysisResult(DataKind OutputKind, IReadOnlyList<string> Errors);

    /// <summary>
    /// 数学表达式静态分析器。
    /// 剥离字符串字面量后提取函数调用（成员调用 a.len() 不参与；in 为原生运算符不按函数处理），
    /// 比对函数目录报告未知函数，并按变量类型/表达式用法按序推导输出类型：
    /// 数组模式（曲线变量 + count/in 数组操作 → 值）→ 字符串输入（仅字符串/转换/条件函数 → 字符串）→
    /// 条件函数分支推断 → tostring → 逐点曲线/标量。
    /// 供编辑器表达式校验、连线约束与图类型推断共用。
    /// </summary>
    public static class MathExpressionAnalyzer
    {
        /// <summary>函数调用 token（负向后顾排除成员调用 a.len()）</summary>
        private static readonly Regex FunctionCallRegex = new(@"(?<![\w.])([a-zA-Z_]\w*)\s*\(", RegexOptions.Compiled);

        /// <summary>in 运算符 token（负向后顾排除 a.in 成员访问；词边界排除 sin/int 等内含 in 的单词）</summary>
        private static readonly Regex InOperatorRegex = new(@"(?<![\w.])in\b", RegexOptions.Compiled);

        /// <summary>字符串字面量（Flee 双引号语法，支持 \" 转义）</summary>
        private static readonly Regex StringLiteralRegex = new("\"(?:[^\"\\\\]|\\\\.)*\"", RegexOptions.Compiled);

        /// <summary>已知函数名（目录小写名，大小写不敏感比对）</summary>
        private static readonly HashSet<string> KnownFunctions = new(
            ExpressionFunctionCatalog.Functions.Select(f => f.Name), StringComparer.OrdinalIgnoreCase);

        /// <summary>函数分类查找表</summary>
        private static readonly Dictionary<string, ExpressionFunctionCategory> CategoryByFunction =
            ExpressionFunctionCatalog.Functions.ToDictionary(f => f.Name, f => f.Category, StringComparer.OrdinalIgnoreCase);

        /// <summary>字符串输入允许的函数分类（字符串处理/转换/条件）</summary>
        private static readonly ExpressionFunctionCategory[] StringInputAllowedCategories =
        [
            ExpressionFunctionCategory.String,
            ExpressionFunctionCategory.Conversion,
            ExpressionFunctionCategory.Condition
        ];

        /// <summary>数组模式允许的函数名（其余函数一律不允许；in 为原生运算符）</summary>
        private static readonly string[] ArrayModeAllowedFunctions = ["coalesce", "count"];

        /// <summary>
        /// 静态分析表达式：返回推断的输出类型与全部错误（错误为空表示通过）。
        /// </summary>
        /// <param name="expression">表达式文本</param>
        /// <param name="variables">变量列表（名称/类型/轴）</param>
        public static ExpressionAnalysisResult Analyze(string expression, IReadOnlyList<ExpressionVariable> variables)
        {
            ArgumentNullException.ThrowIfNull(variables);

            List<string> errors = [];

            if (string.IsNullOrWhiteSpace(expression))
            {
                errors.Add("表达式为空");
                return new ExpressionAnalysisResult(DataKind.None, errors);
            }

            // 字符串字面量：剥离后提取函数调用（避免字面量内文本被误识别）
            bool hasStringLiteral = StringLiteralRegex.IsMatch(expression);
            string stripped = StringLiteralRegex.Replace(expression, " ");
            HashSet<string> functions = ExtractFunctionNames(stripped);

            // 未知函数（按名称排序保证错误顺序稳定）
            foreach (string name in functions
                .Where(f => !KnownFunctions.Contains(f))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                errors.Add($"未知函数：{name.ToLowerInvariant()}");
            }

            bool hasCurveVariable = variables.Any(v => v.Kind == DataKind.Curve);
            // 数组模式自动判定：存在曲线变量且表达式使用数组操作（count 函数或 in 运算符）时按 double[] 数组注入
            bool hasArrayVariable = hasCurveVariable && UsesArrayOperations(expression);
            bool hasPointwiseCurve = hasCurveVariable && !hasArrayVariable;
            bool hasStringVariable = variables.Any(v => v.Kind == DataKind.String);
            bool calledTostring = functions.Contains("tostring");

            // 规则 1：数组模式——函数仅允许 coalesce/count（in 为原生运算符）；输出值类型
            if (hasArrayVariable)
            {
                if (functions.Any(f => !ArrayModeAllowedFunctions.Contains(f, StringComparer.OrdinalIgnoreCase)))
                {
                    errors.Add("数组操作（count/in）仅允许搭配 coalesce/in/count 函数");
                }

                return new ExpressionAnalysisResult(DataKind.Value, errors);
            }

            // 规则 2：字符串输入——函数仅允许字符串处理/转换/条件类；输出字符串类型
            if (hasStringVariable)
            {
                if (functions.Any(f => !StringInputAllowedCategories.Contains(GetCategory(f))))
                {
                    errors.Add("字符串输入仅允许使用字符串处理/转换/条件函数");
                }

                return new ExpressionAnalysisResult(DataKind.String, errors);
            }

            // 规则 3：条件函数按分支类型推断——含字符串字面量/字符串变量/tostring 即字符串语义
            bool usesConditionFunction = functions.Contains("if") || functions.Contains("iif");
            if (usesConditionFunction && (hasStringLiteral || hasStringVariable || calledTostring))
            {
                return new ExpressionAnalysisResult(DataKind.String, errors);
            }

            // 规则 4：使用 tostring 输出字符串
            if (calledTostring)
            {
                return new ExpressionAnalysisResult(DataKind.String, errors);
            }

            // 规则 5：逐点曲线变量参与 → 曲线；否则标量值
            return new ExpressionAnalysisResult(hasPointwiseCurve ? DataKind.Curve : DataKind.Value, errors);
        }

        /// <summary>
        /// 表达式是否使用数组操作（count 函数调用或 in 运算符）。
        /// 编辑器校验与运行时求值共用：曲线变量在含数组操作时按 double[] 数组注入单次求值，否则逐点注入。
        /// </summary>
        public static bool UsesArrayOperations(string expression)
        {
            if (string.IsNullOrWhiteSpace(expression))
            {
                return false;
            }

            string stripped = StringLiteralRegex.Replace(expression, " ");
            return ExtractFunctionNames(stripped).Contains("count") || InOperatorRegex.IsMatch(stripped);
        }

        /// <summary>提取函数调用名（忽略大小写去重；in 为原生运算符不按函数处理）</summary>
        private static HashSet<string> ExtractFunctionNames(string stripped)
        {
            HashSet<string> names = new(StringComparer.OrdinalIgnoreCase);
            foreach (Match match in FunctionCallRegex.Matches(stripped))
            {
                string name = match.Groups[1].Value;
                if (name.Equals("in", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                names.Add(name);
            }

            return names;
        }

        /// <summary>查找函数分类（未知名按数学类兜底，配合未知函数错误一并提示）</summary>
        private static ExpressionFunctionCategory GetCategory(string name) =>
            CategoryByFunction.TryGetValue(name, out ExpressionFunctionCategory category)
                ? category
                : ExpressionFunctionCategory.Math;
    }
}
