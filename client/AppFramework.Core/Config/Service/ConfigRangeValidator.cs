using System.Collections;
using System.Reflection;
using AppFramework.Core.Config.Model;

namespace AppFramework.Core.Config.Service
{
    /// <summary>
    /// 基于 <see cref="Model.ConfigRangeAttribute"/> 的通用范围校验器。
    /// 反射扫描对象（含嵌套复杂对象与集合元素）所有带注解的可写 numeric 属性，
    /// 值越出 [Minimum, Maximum] 时产出一条错误信息（含默认值提示）。
    /// 由 <see cref="ConfigManager"/> 在加载后 / 保存前与 <c>IConfigItem.Validate()</c> 一同触发。
    /// </summary>
    internal static class ConfigRangeValidator
    {
        /// <summary>递归深度上限，防御异常配置结构的深链。</summary>
        private const int MaxDepth = 8;

        /// <summary>校验对象所有带 [ConfigRange] 的 numeric 属性，返回越界错误列表（空 = 通过）。</summary>
        public static IEnumerable<string> Validate(object root)
        {
            ArgumentNullException.ThrowIfNull(root);

            var errors = new List<string>();
            // 引用集防环：同一实例只访问一次（值类型装箱后各自独立，不受影响）
            var visited = new HashSet<ReferenceEqualityComparerWrapper>();
            Walk(root, visited, 0, errors);
            return errors;
        }

        private static void Walk(object obj, HashSet<ReferenceEqualityComparerWrapper> visited, int depth, List<string> errors)
        {
            if (obj is null || depth > MaxDepth || !visited.Add(new ReferenceEqualityComparerWrapper(obj)))
            {
                return;
            }

            Type type = obj.GetType();

            // ① 当前对象上带注解的 numeric 属性：判定范围
            foreach (ConfigRangeResolver.AnnotatedProperty annotated in ConfigRangeResolver.GetAnnotated(type))
            {
                object? raw;
                try
                {
                    raw = annotated.Property.GetValue(obj);
                }
                catch (Exception)
                {
                    continue;
                }
                if (raw is null)
                {
                    continue; // null（可空数值未赋值）视为未设置，不判越界
                }
                if (!ConfigRangeResolver.TryToDouble(raw, out double value))
                {
                    continue;
                }

                ConfigRangeAttribute range = annotated.Range;
                if (value < range.Minimum || value > range.Maximum)
                {
                    double def = ConfigRangeResolver.ResolveDefaultValue(type, annotated.Property, range);
                    errors.Add($"{annotated.Property.Name} 超出范围 [{range.Minimum}, {range.Maximum}]（默认 {def}）: {value}");
                }
            }

            // ② 递归进入非 numeric 的复杂对象属性与集合元素（未标注也继续，以覆盖嵌套层里的标注属性）
            foreach (PropertyInfo prop in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                if (!prop.CanRead || ConfigRangeResolver.IsNumeric(prop.PropertyType))
                {
                    continue;
                }
                if (prop.GetIndexParameters().Length > 0)
                {
                    continue; // 索引器跳过
                }

                object? child;
                try
                {
                    child = prop.GetValue(obj);
                }
                catch (Exception)
                {
                    continue;
                }
                if (child is null)
                {
                    continue;
                }

                RecurseChild(child, visited, depth, errors);
            }
        }

        private static void RecurseChild(object child, HashSet<ReferenceEqualityComparerWrapper> visited, int depth, List<string> errors)
        {
            if (child is string)
            {
                return; // string 不递归
            }

            if (child is IEnumerable enumerable and not ValueType)
            {
                foreach (object? item in enumerable)
                {
                    if (item is not null && !ConfigRangeResolver.IsNumeric(item.GetType()))
                    {
                        Walk(item, visited, depth + 1, errors);
                    }
                }
                return;
            }

            // 普通复杂对象（非基元、非 string）：继续下钻
            Type childType = child.GetType();
            if (childType.IsPrimitive || childType.IsEnum || childType == typeof(decimal) || childType == typeof(DateTime))
            {
                return;
            }
            Walk(child, visited, depth + 1, errors);
        }

        /// <summary>
        /// 引用相等比较包装：让 visited 按「同一实例引用」而非值相等去重，
        /// 避免两个值相等但语义独立的实例被误跳过，同时防止环形引用无限下钻。
        /// </summary>
        private readonly struct ReferenceEqualityComparerWrapper : IEquatable<ReferenceEqualityComparerWrapper>
        {
            private readonly object _value;

            public ReferenceEqualityComparerWrapper(object value) => _value = value;

            public bool Equals(ReferenceEqualityComparerWrapper other)
                => ReferenceEqualityComparer.Instance.Equals(_value, other._value);

            public override bool Equals(object? obj)
                => obj is ReferenceEqualityComparerWrapper other && Equals(other);

            public override int GetHashCode()
                => ReferenceEqualityComparer.Instance.GetHashCode(_value);
        }
    }
}
