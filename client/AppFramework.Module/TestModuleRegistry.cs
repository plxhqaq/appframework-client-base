using AppFramework.Core.Internationalization;

namespace AppFramework.Module
{
    /// <summary>
    /// 测试模块注册表：按 <see cref="ITestModuleDescriptor.ModuleId"/> 索引全部描述符。
    /// 由宿主在组合根用集中清单（TestModules.All）构造并注册为单例。
    /// </summary>
    public interface ITestModuleRegistry
    {
        /// <summary>全部模块（有序，宿主清单顺序）</summary>
        IReadOnlyList<ITestModuleDescriptor> Modules { get; }

        /// <summary>按 ModuleId 精确获取；空/未知返回 null</summary>
        ITestModuleDescriptor? Get(string moduleId);

        /// <summary>按 ModuleId 解析，空/未知回退首个模块（兼容旧配置零迁移）</summary>
        ITestModuleDescriptor ResolveOrDefault(string? moduleId);
    }

    /// <inheritdoc cref="ITestModuleRegistry" />
    public sealed class TestModuleRegistry : ITestModuleRegistry
    {
        private readonly IReadOnlyList<ITestModuleDescriptor> _modules;
        private readonly Dictionary<string, ITestModuleDescriptor> _byId;

        /// <param name="modules">集中清单（宿主 TestModules.All）</param>
        public TestModuleRegistry(IEnumerable<ITestModuleDescriptor> modules)
        {
            ArgumentNullException.ThrowIfNull(modules);
            _modules = modules.ToList();
            _byId = new Dictionary<string, ITestModuleDescriptor>(StringComparer.OrdinalIgnoreCase);
            foreach (ITestModuleDescriptor module in _modules)
            {
                // 后注册覆盖同 Id（宿主清单应保证 ModuleId 唯一）
                _byId[module.ModuleId] = module;
            }
        }

        /// <inheritdoc />
        public IReadOnlyList<ITestModuleDescriptor> Modules => _modules;

        /// <inheritdoc />
        public ITestModuleDescriptor? Get(string moduleId)
            => !string.IsNullOrEmpty(moduleId) && _byId.TryGetValue(moduleId, out ITestModuleDescriptor? module)
                ? module
                : null;

        /// <inheritdoc />
        public ITestModuleDescriptor ResolveOrDefault(string? moduleId)
        {
            ITestModuleDescriptor? resolved = Get(moduleId ?? string.Empty);
            if (resolved is not null)
            {
                return resolved;
            }

            if (_modules.Count == 0)
            {
                throw new InvalidOperationException(LanguageManager.Instance["EXC_NoTestModuleRegistered"]);
            }

            return _modules[0];
        }
    }
}
