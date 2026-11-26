using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using AppFramework.Core.Config.Model;

namespace AppFramework.Core.Config.Service
{
    /// <summary>
    /// <see cref="ConfigRangeAttribute"/> 的反射读取与默认值解析共享工具。
    /// 校验器（<see cref="ConfigRangeValidator"/>）与 UI 标记扩展（AppFramework.UI 的 ConfigRangeExtension）
    /// 都经此获取注解信息与默认值回退结果，保证两端语义一致、反射只跑一次。
    /// </summary>
    public static class ConfigRangeResolver
    {
        // 按 Type 缓存「带 [ConfigRange] 的可写 numeric 属性」清单，避免重复反射。
        private static readonly ConcurrentDictionary<Type, AnnotatedProperty[]> _annotatedCache = new();

        // 按 Type 缓存一个「新实例快照」，用于读取属性初始化器值作为默认回退（避免重复实例化）。
        private static readonly ConcurrentDictionary<Type, object?> _freshCache = new();

        /// <summary>携带 <see cref="ConfigRangeAttribute"/> 的 numeric 属性及其注解。</summary>
        public sealed record AnnotatedProperty(PropertyInfo Property, ConfigRangeAttribute Range);

        /// <summary>取某类型上所有带 [ConfigRange] 的可写 numeric 属性（缓存）。</summary>
        public static AnnotatedProperty[] GetAnnotated(Type type)
            => _annotatedCache.GetOrAdd(type, BuildAnnotated);

        private static AnnotatedProperty[] BuildAnnotated(Type type)
        {
            PropertyInfo[] props = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
            var list = new List<AnnotatedProperty>(props.Length);
            foreach (PropertyInfo prop in props)
            {
                if (!prop.CanRead || !prop.CanWrite)
                {
                    continue;
                }
                if (!IsNumeric(prop.PropertyType))
                {
                    continue;
                }
                ConfigRangeAttribute? range = prop.GetCustomAttribute<ConfigRangeAttribute>(inherit: false);
                if (range is not null)
                {
                    list.Add(new AnnotatedProperty(prop, range));
                }
            }
            return [.. list];
        }

        /// <summary>按属性名查其 [ConfigRange] 注解（供 UI 标记扩展使用；不存在返回 null）。</summary>
        public static ConfigRangeAttribute? FindAttribute(Type type, string propertyName)
        {
            PropertyInfo? prop = type.GetProperty(propertyName, BindingFlags.Public | BindingFlags.Instance);
            return prop?.GetCustomAttribute<ConfigRangeAttribute>(inherit: false);
        }

        /// <summary>
        /// 解析默认值回退链：注解 DefaultValue → 新实例上该属性的初始化器值 → default(T)（数值为 0）。
        /// </summary>
        public static double ResolveDefaultValue(Type type, PropertyInfo property, ConfigRangeAttribute? range)
        {
            if (range is { HasDefaultValue: true })
            {
                return range.DefaultValue;
            }

            object? fresh = GetFreshSnapshot(type);
            if (fresh is not null)
            {
                try
                {
                    object? raw = property.GetValue(fresh);
                    if (raw is not null && TryToDouble(raw, out double value))
                    {
                        return value;
                    }
                }
                catch (Exception)
                {
                    // 读取快照失败：回退到类型默认（0）
                }
            }

            return 0d;
        }

        /// <summary>取类型的新实例快照（缓存）；无可空参数构造或构造异常时返回 null。</summary>
        private static object? GetFreshSnapshot(Type type)
            => _freshCache.GetOrAdd(type, static t =>
            {
                try
                {
                    return Activator.CreateInstance(t);
                }
                catch (Exception)
                {
                    return null;
                }
            });

        /// <summary>是否为受支持的 numeric 类型（整数族 + 浮点族；不含 decimal 的精度语义）。</summary>
        public static bool IsNumeric(Type type)
        {
            Type underlying = Nullable.GetUnderlyingType(type) ?? type;
            return underlying == typeof(sbyte) || underlying == typeof(byte)
                || underlying == typeof(short) || underlying == typeof(ushort)
                || underlying == typeof(int) || underlying == typeof(uint)
                || underlying == typeof(long) || underlying == typeof(ulong)
                || underlying == typeof(float) || underlying == typeof(double)
                || underlying == typeof(decimal);
        }

        /// <summary>把 numeric 值安全转为 double 以便与注解上下限比较。</summary>
        public static bool TryToDouble(object value, out double result)
        {
            switch (value)
            {
                case double d:
                    result = d;
                    return true;
                case float f:
                    result = f;
                    return true;
                case decimal m:
                    result = (double)m;
                    return true;
                case int i:
                    result = i;
                    return true;
                case long l:
                    result = l;
                    return true;
                case uint ui:
                    result = ui;
                    return true;
                case ulong ul:
                    result = ul;
                    return true;
                case short s:
                    result = s;
                    return true;
                case ushort us:
                    result = us;
                    return true;
                case byte b:
                    result = b;
                    return true;
                case sbyte sb:
                    result = sb;
                    return true;
                default:
                    try
                    {
                        result = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                        return true;
                    }
                    catch (Exception)
                    {
                        result = 0d;
                        return false;
                    }
            }
        }
    }
}
