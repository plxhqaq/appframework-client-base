using System.Collections.Concurrent;
using System.Text.Json;
using AppFramework.Data.Processing.Abstractions;
using AppFramework.Data.Processing.Models;
using Flee.PublicTypes;

namespace AppFramework.Data.Processing.Tools.Expression
{
    /// <summary>
    /// 数学表达式计算工具（算法处理分区）。覆盖旧 CalculateTestParamsModel.CustomFormula。
    /// 使用 Flee 表达式引擎（netstandard2.0，语法与旧档案一致），注册内置函数库
    /// （<see cref="ExpressionFunctionLibrary"/>：sqrt/abs/len/tostring/coalesce/count 等，
    /// 调用大小写不敏感，可直接小写），编译结果按表达式字符串缓存；
    /// 变量值每次求值前设置，多线程并发求值通过 per-expression 锁保护。
    /// 参数：expression(Flee 表达式字符串)、
    /// variables(字典：表达式变量名 → 直接上游节点名)、
    /// variableAxes(可选字典：变量名 → "X"/"Y"，点/曲线变量取值方式，默认 "Y")。
    /// 输出：变量均为值/点时输出表达式计算值（点变量折算首点标量）；
    /// 曲线变量且表达式含数组操作（count/in）时按 double[] 数组注入单次求值（配合 coalesce/in/count 函数）；
    /// 否则存在曲线变量时逐点求值输出曲线（X=主曲线 X 轴，自定义滤波器语义）；
    /// 字符串结果经 StringValue 载荷输出。
    /// </summary>
    public sealed class MathExpressionTool : IDataProcessingTool
    {
        /// <summary>
        /// 编译缓存条目：表达式编译一次，重复求值仅设置变量。
        /// </summary>
        private sealed class CachedExpression
        {
            public ExpressionContext Context { get; init; } = null!;
            public IDynamicExpression Expression { get; init; } = null!;
            public object Lock { get; } = new();
        }

        private readonly ConcurrentDictionary<string, CachedExpression> _cache = new(StringComparer.Ordinal);

        /// <inheritdoc />
        public string ToolId => "Math.Expression";

        /// <inheritdoc />
        public string DisplayName => "数学表达式";

        /// <inheritdoc />
        public string Description => "Flee数学表达式计算(如 \"a*0.5+sqrt(b)\"，内置小写函数库：sqrt/abs/len/tostring/coalesce/count 等，大小写不敏感)。参数：expression=表达式字符串、variables=字典(表达式变量名→直接上游节点名)、variableAxes=可选字典(变量名→X/Y取值方式,默认Y)。曲线变量含数组操作(count/in)时按数组单次求值(配合coalesce/in/count)，否则逐点求值输出曲线；字符串结果直接输出"
        ;

        /// <inheritdoc />
        public ToolCategory Category => ToolCategory.Algorithm;

        /// <inheritdoc />
        public DataKind OutputKind => DataKind.Dynamic;

        /// <inheritdoc />
        public ToolInputConstraint InputConstraint => ToolInputConstraint.Unrestricted;

        /// <inheritdoc />
        public IReadOnlyList<ToolParameterDescriptor> GetParameterDescriptors() => [];

        /// <inheritdoc />
        public ToolResult Execute(ToolExecutionContext context, CancellationToken cancellationToken = default)
        {
            if (!context.Parameters.TryGetValue("expression", out object? expressionObj)
                || expressionObj is not string expressionText
                || string.IsNullOrWhiteSpace(expressionText))
            {
                return ToolResult.Fail("expression 参数缺失或为空");
            }

            // 变量映射：表达式变量名 → 直接上游节点名
            IReadOnlyDictionary<string, string> variableMap = ParseVariableMap(
                context.Parameters.TryGetValue("variables", out object? variablesObj) ? variablesObj : null);

            // 取值轴映射（可选）：变量名 → "X"/"Y"，点/曲线变量的取值轴，默认 Y
            IReadOnlyDictionary<string, string> variableAxes = ParseVariableAxes(
                context.Parameters.TryGetValue("variableAxes", out object? axesObj) ? axesObj : null);

            // 数组模式自动判定：存在曲线变量且表达式含数组操作（count/in）时按 double[] 注入单次求值，否则逐点注入
            bool arrayMode = MathExpressionAnalyzer.UsesArrayOperations(expressionText);

            // 类型感知解析变量值：曲线 → 数组变量（数组模式单次求值）或逐点变量（X/Y 轴逐点求值）；
            // 点 → 首点按轴折算标量；值/字符串 → 标量
            Dictionary<string, object> scalarValues = [];
            List<(string Name, CurveData Curve, string Axis)> curveVariables = [];
            List<(string Name, double[] Values, string Axis)> arrayVariables = [];

            foreach (KeyValuePair<string, string> pair in variableMap)
            {
                NodeOutput? input = context.GetInput(pair.Value);
                if (input is null)
                {
                    return ToolResult.Fail($"变量 {pair.Key} 引用的上游节点 \"{pair.Value}\" 无输出值（可能执行失败或未连接）");
                }

                string axis = variableAxes.TryGetValue(pair.Key, out string? axisValue) && axisValue is "X" or "Y"
                    ? axisValue
                    : "Y";

                if (input.Curve is not null)
                {
                    if (arrayMode)
                    {
                        arrayVariables.Add((pair.Key, axis == "X" ? input.Curve.X : input.Curve.Y, axis));
                    }
                    else
                    {
                        curveVariables.Add((pair.Key, input.Curve, axis));
                    }
                }
                else if (input.Points is { Count: > 0 })
                {
                    // 点变量：首点按轴取 X/Y（与输出节点首点判定语义一致）
                    scalarValues[pair.Key] = axis == "X" ? input.Points[0].X : input.Points[0].Y;
                }
                else if (input.Value.HasValue)
                {
                    scalarValues[pair.Key] = input.Value.Value;
                }
                else if (input.StringValue is not null)
                {
                    scalarValues[pair.Key] = input.StringValue;
                }
                else
                {
                    return ToolResult.Fail($"变量 {pair.Key} 引用的上游节点 \"{pair.Value}\" 无输出值（可能执行失败或未连接）");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            // 编译缓存键 = 表达式文本 + 变量名/类型集合：Flee 在编译期绑定标识符，
            // 同一文本配不同变量集合不能复用已编译实例（否则找不到变量或读到从未赋值的旧变量）。
            List<(string Name, char Kind)> shape = [];
            foreach ((string name, _, _) in arrayVariables)
            {
                shape.Add((name, 'a'));
            }

            foreach ((string name, _, _) in curveVariables)
            {
                shape.Add((name, 'd'));
            }

            foreach (KeyValuePair<string, object> pair in scalarValues)
            {
                shape.Add((pair.Key, pair.Value is string ? 's' : 'd'));
            }

            shape.Sort(static (left, right) => string.CompareOrdinal(left.Name, right.Name));
            string cacheKey = expressionText
                + "\u0001"
                + string.Join(";", shape.Select(static item => $"{item.Name}:{item.Kind}"));

            // 获取（或编译）缓存表达式（注册内置函数库：sqrt/abs/len/tostring/coalesce/count 等，调用大小写不敏感）
            CachedExpression cached;
            try
            {
                cached = _cache.GetOrAdd(cacheKey, _ =>
                {
                    ExpressionContext expressionContext = new();
                    expressionContext.Imports.AddType(typeof(ExpressionFunctionLibrary));
                    // 编译前必须声明自变量：Flee 的 dynamic 编译在 Build 期就要解析标识符，
                    // 缺少声明会抛 “IdentifierElement: Could not find a field/property/variable”，
                    // 使节点运行时永远无输出（编辑器校验因先 DefineVariable 而通过，掩盖了该缺陷）。
                    foreach ((string name, char kind) in shape)
                    {
                        expressionContext.Variables.DefineVariable(name, kind switch
                        {
                            'a' => typeof(double[]),
                            's' => typeof(string),
                            _ => typeof(double)
                        });
                    }

                    IDynamicExpression dynamicExpression = expressionContext.CompileDynamic(expressionText);
                    return new CachedExpression
                    {
                        Context = expressionContext,
                        Expression = dynamicExpression
                    };
                });
            }
            catch (Exception ex)
            {
                return ToolResult.Fail($"表达式编译失败：{ex.Message}");
            }

            // 求值模式 1：数组模式（曲线变量 + count/in 数组操作）→ 单次求值（数组与标量一次注入）
            if (arrayVariables.Count > 0)
            {
                object? arrayResult;
                lock (cached.Lock)
                {
                    foreach (KeyValuePair<string, object> pair in scalarValues)
                    {
                        cached.Context.Variables[pair.Key] = pair.Value;
                    }

                    foreach ((string name, double[] values, _) in arrayVariables)
                    {
                        cached.Context.Variables[name] = values;
                    }

                    try
                    {
                        arrayResult = cached.Expression.Evaluate();
                    }
                    catch (ExpressionCompileException ex)
                    {
                        return ToolResult.Fail($"表达式编译/求值失败：{ex.Message}");
                    }
                }

                return MapResult(arrayResult);
            }

            if (curveVariables.Count == 0)
            {
                // 求值模式 2：纯标量求值（变量均为值/点折算标量/字符串）
                // 并发求值保护：Flee 变量字典非线程安全
                object? result;
                lock (cached.Lock)
                {
                    foreach (KeyValuePair<string, object> pair in scalarValues)
                    {
                        cached.Context.Variables[pair.Key] = pair.Value;
                    }

                    try
                    {
                        result = cached.Expression.Evaluate();
                    }
                    catch (ExpressionCompileException ex)
                    {
                        return ToolResult.Fail($"表达式编译/求值失败：{ex.Message}");
                    }
                }

                return MapResult(result);
            }

            // 求值模式 3：曲线变量逐点求值（所有曲线长度须一致；输出 X 轴取主曲线 X）
            CurveData master = curveVariables[0].Curve;
            int count = master.Count;
            foreach ((string name, CurveData curve, _) in curveVariables)
            {
                if (curve.Count != count)
                {
                    return ToolResult.Fail($"曲线长度不一致：变量 {name} 为 {curve.Count} 点，变量 {curveVariables[0].Name} 为 {count} 点");
                }
            }

            double[] resultY = new double[count];
            // 并发求值保护：逐点求值全程在锁内（复用编译缓存；标量变量恒定，循环外一次设置）
            lock (cached.Lock)
            {
                foreach (KeyValuePair<string, object> pair in scalarValues)
                {
                    cached.Context.Variables[pair.Key] = pair.Value;
                }

                for (int i = 0; i < count; i++)
                {
                    foreach ((string name, CurveData curve, string axis) in curveVariables)
                    {
                        cached.Context.Variables[name] = axis == "X" ? curve.X[i] : curve.Y[i];
                    }

                    object? result;
                    try
                    {
                        result = cached.Expression.Evaluate();
                    }
                    catch (ExpressionCompileException ex)
                    {
                        return ToolResult.Fail($"表达式编译/求值失败：{ex.Message}");
                    }

                    // 逐点模式下首点结果为字符串（如 tostring 逐点）：以该字符串作为整体输出
                    if (i == 0 && result is string firstText)
                    {
                        return ToolResult.Success(null, stringValue: firstText);
                    }

                    if (result is null || !TryToDouble(result, out double numericResult))
                    {
                        return ToolResult.Fail($"表达式结果非数值：{result}");
                    }

                    resultY[i] = numericResult;
                }
            }

            // 逐点重写 Y，点数与主曲线一致：时间轴原样继承
            return ToolResult.Success(null, new CurveData(master.X, resultY, master.Time));
        }

        /// <summary>
        /// 解析 variables/variableAxes 参数（键 → 字符串值）。
        /// 兼容内存 Dictionary（STJ 拉平后的 <c>object?</c> 值）与原始 JSON 对象（<see cref="JsonElement"/>）两种载荷形态。
        /// </summary>
        public static IReadOnlyDictionary<string, string> ParseVariableMap(object? variablesObj)
        {
            Dictionary<string, string> map = new(StringComparer.Ordinal);
            CollectEntries(variablesObj, map);
            return map;
        }

        /// <summary>
        /// 解析 variableAxes 参数（变量名 → "X"/"Y"），非法值忽略；旧档案的 "XArray"/"YArray" 归一为 "X"/"Y"。
        /// </summary>
        public static IReadOnlyDictionary<string, string> ParseVariableAxes(object? axesObj)
        {
            Dictionary<string, string> axes = new(StringComparer.Ordinal);
            foreach (KeyValuePair<string, string> pair in ParseVariableMap(axesObj))
            {
                string? normalized = pair.Value switch
                {
                    "X" or "XArray" => "X",
                    "Y" or "YArray" => "Y",
                    _ => null
                };
                if (normalized is not null)
                {
                    axes[pair.Key] = normalized;
                }
            }

            return axes;
        }

        private static void CollectEntries(object? variablesObj, Dictionary<string, string> map)
        {
            switch (variablesObj)
            {
                case Dictionary<string, object?> dict:
                    foreach (KeyValuePair<string, object?> pair in dict)
                    {
                        if (pair.Value is not null)
                        {
                            map[pair.Key] = pair.Value.ToString()!;
                        }
                    }
                    break;

                case IEnumerable<KeyValuePair<string, object?>> enumerable:
                    foreach (KeyValuePair<string, object?> pair in enumerable)
                    {
                        if (pair.Value is not null)
                        {
                            map[pair.Key] = pair.Value.ToString()!;
                        }
                    }
                    break;

                case JsonElement element when element.ValueKind == JsonValueKind.Object:
                    foreach (JsonProperty prop in element.EnumerateObject())
                    {
                        if (prop.Value.ValueKind != JsonValueKind.Null)
                        {
                            map[prop.Name] = prop.Value.ToString();
                        }
                    }
                    break;
            }
        }

        /// <summary>
        /// 表达式求值结果映射：字符串 → StringValue 载荷；布尔 → 1/0；数值 → Value；其余/空 → 失败。
        /// </summary>
        private static ToolResult MapResult(object? result)
        {
            if (result is string text)
            {
                return ToolResult.Success(null, stringValue: text);
            }

            if (result is bool flag)
            {
                return ToolResult.Success(flag ? 1 : 0);
            }

            if (result is not null && TryToDouble(result, out double numericResult))
            {
                return ToolResult.Success(numericResult);
            }

            return ToolResult.Fail($"表达式结果非数值：{result}");
        }

        private static bool TryToDouble(object value, out double result)
        {
            switch (value)
            {
                case double d:
                    result = d;
                    return true;
                case float f:
                    result = f;
                    return true;
                case int i:
                    result = i;
                    return true;
                case long l:
                    result = l;
                    return true;
                case decimal m:
                    result = (double)m;
                    return true;
                case IConvertible convertible:
                    try
                    {
                        result = convertible.ToDouble(System.Globalization.CultureInfo.InvariantCulture);
                        return true;
                    }
                    catch
                    {
                        result = 0;
                        return false;
                    }
                default:
                    result = 0;
                    return false;
            }
        }
    }
}
