using System.Reflection;

namespace AppFramework.Core.Config
{
    /// <summary>
    /// C11: 配置默认值辅助。通过反射从新实例拷贝属性值，
    /// 使属性初始化器成为唯一的默认值来源，消除 ResetToDefault 与初始化器的双份维护。
    /// </summary>
    public static class ConfigDefaults
    {
        private static readonly Dictionary<Type, PropertyInfo[]> _cache = [];
        private static readonly object _lock = new();

        /// <summary>
        /// 将 <paramref name="target"/> 的所有公共可写属性替换为同类型新实例的对应值。
        /// 调用方通常写 <c>ConfigDefaults.CopyFromFresh(this);</c>。
        /// </summary>
        public static void CopyFromFresh<T>(T target) where T : new()
        {
            ArgumentNullException.ThrowIfNull(target);

            PropertyInfo[] props = GetWritableProperties(typeof(T));
            T source = new();

            foreach (PropertyInfo prop in props)
            {
                object? value = prop.GetValue(source);
                prop.SetValue(target, value);
            }
        }

        private static PropertyInfo[] GetWritableProperties(Type type)
        {
            lock (_lock)
            {
                if (_cache.TryGetValue(type, out PropertyInfo[]? cached))
                {
                    return cached;
                }
            }

            PropertyInfo[] props = type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.CanWrite && p.CanRead && p.GetIndexParameters().Length == 0)
                // 排除 Version 属性（版本号为元数据不应被重置覆盖）
                .Where(p => p.Name != "Version")
                .ToArray();

            lock (_lock)
            {
                _cache[type] = props;
            }

            return props;
        }
    }
}
