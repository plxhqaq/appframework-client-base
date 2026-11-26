using AppFramework.Data.Processing.Models;
using Flee.PublicTypes;

namespace AppFramework.Data.Processing.Tools.Expression
{
    /// <summary>
    /// 数学表达式静态校验器（编辑器输入后即时校验用）。
    /// 先经 <see cref="MathExpressionAnalyzer"/> 静态分析（函数目录比对与类型规则），
    /// 再按 <see cref="MathExpressionTool"/> 同一注册方式（内置函数库 + 变量按类型注入）编译验证，
    /// 保证校验结果与运行时求值行为一致。
    /// </summary>
    public static class MathExpressionValidator
    {
        /// <summary>
        /// 校验表达式合法性。
        /// </summary>
        /// <param name="expression">表达式字符串</param>
        /// <param name="variables">表达式变量列表（名称/输出类型/取值轴）</param>
        /// <returns>合法返回 null；非法返回错误信息（多条用"；"连接）</returns>
        public static string? Validate(string expression, IReadOnlyList<ExpressionVariable> variables)
        {
            ArgumentNullException.ThrowIfNull(variables);

            // 静态分析：函数目录比对与类型规则（错误优先于编译校验反馈）
            ExpressionAnalysisResult analysis = MathExpressionAnalyzer.Analyze(expression, variables);
            if (analysis.Errors.Count > 0)
            {
                return string.Join("；", analysis.Errors);
            }

            // 编译校验：与运行时同一注册方式（内置函数库 + 变量按类型注入）
            bool arrayMode = MathExpressionAnalyzer.UsesArrayOperations(expression);
            try
            {
                ExpressionContext context = new();
                context.Imports.AddType(typeof(ExpressionFunctionLibrary));
                foreach (ExpressionVariable variable in variables)
                {
                    if (!string.IsNullOrWhiteSpace(variable.Name))
                    {
                        context.Variables.DefineVariable(variable.Name, GetVariableType(variable, arrayMode));
                    }
                }

                context.CompileDynamic(expression);
                return null;
            }
            catch (ExpressionCompileException ex)
            {
                return ex.Message;
            }
            catch (Exception ex)
            {
                // 变量定义/函数库注册等 Flee 内部异常兜底：转为校验错误返回而非向上传播
                return ex.Message;
            }
        }

        /// <summary>变量类型：数组模式曲线 → double[]；字符串 → string；其余（值/点/逐点曲线）→ double</summary>
        private static Type GetVariableType(ExpressionVariable variable, bool arrayMode) => variable.Kind switch
        {
            DataKind.Curve when arrayMode => typeof(double[]),
            DataKind.String => typeof(string),
            _ => typeof(double)
        };
    }
}
