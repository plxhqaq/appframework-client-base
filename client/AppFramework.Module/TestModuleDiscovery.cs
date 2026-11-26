// ============================================================================
//  文件：TestModuleDiscovery.cs
//  说明：测试模块清单的程序集扫描发现核心（G6-11 · B3）。
//        与已验证的 AddDataProcessingToolsFromAssembly 同型：扫带 <see cref="TestModuleAttribute"/>
//        标记且实现 <see cref="ITestModuleDescriptor"/> 的非抽象具体类，按 (Order, ModuleId, 类型名)
//        稳定排序后经参数化构造函数实例化。
//        ——「决定扫哪些程序集」的命名筛（<see cref="SelectModuleAssemblyNames"/>）与
//        「从候选类型产出描述符」的纯核心（<see cref="DiscoverFromTypes"/>）均不依赖真实装载，
//        可在 Client.Tests 本地单测；真实模块程序集的 Assembly.Load 属组合根启动期、需真机冒烟。
// ============================================================================

using System.Reflection;

namespace AppFramework.Module
{
    /// <summary>
    /// 测试模块扫描装配核心（G6-11）。
    /// </summary>
    public static class TestModuleDiscovery
    {
        /// <summary>模块 UI 程序集命名约定：前缀 <c>AppFramework.Module.</c> 且后缀 <c>.UI</c>。</summary>
        private const string ModuleAssemblyPrefix = "AppFramework.Module.";
        private const string ModuleAssemblySuffix = ".UI";

        /// <summary>
        /// 从入口程序集（组合根 exe）的直接引用清单里，按命名约定筛出模块 UI 程序集名。
        /// <see cref="Assembly.GetReferencedAssemblies"/> 只读元数据名、不触发装载，故本方法纯、可单测。
        /// 排除其它 <c>*.UI</c>（如 <c>AppFramework.Hardware.*.UI</c>，前缀不符）与抽象层 <c>AppFramework.Module.*</c>（后缀不符）。
        /// </summary>
        /// <param name="referenced">入口程序集的直接引用名集合</param>
        public static IReadOnlyList<AssemblyName> SelectModuleAssemblyNames(IEnumerable<AssemblyName> referenced)
        {
            ArgumentNullException.ThrowIfNull(referenced);

            AssemblyName[] matched =
            [
                .. referenced.Where(n =>
                    !string.IsNullOrEmpty(n.Name)
                    && n.Name!.StartsWith(ModuleAssemblyPrefix, StringComparison.Ordinal)
                    && n.Name.EndsWith(ModuleAssemblySuffix, StringComparison.Ordinal)),
            ];
            return matched;
        }

        /// <summary>
        /// 从给定程序集集合发现全部模块描述符（先安全取类型，再交 <see cref="DiscoverFromTypes"/>）。
        /// </summary>
        /// <param name="assemblies">待扫描的程序集</param>
        public static IReadOnlyList<ITestModuleDescriptor> Discover(params Assembly[] assemblies)
        {
            ArgumentNullException.ThrowIfNull(assemblies);
            return DiscoverFromTypes(assemblies.SelectMany(SafeGetTypes));
        }

        /// <summary>
        /// 纯核心：从候选类型发现并实例化描述符，按 (Order, ModuleId 忽略大小写, 类型名) 升序稳定排序。
        /// 不依赖程序集装载状态，供单测直接喂合成类型验证过滤与排序。
        /// </summary>
        /// <param name="candidateTypes">候选类型（可含非描述符，将被过滤）</param>
        public static IReadOnlyList<ITestModuleDescriptor> DiscoverFromTypes(IEnumerable<Type> candidateTypes)
        {
            ArgumentNullException.ThrowIfNull(candidateTypes);

            List<(int Order, string ModuleId, string Name, Type Type)> matches = [];
            foreach (Type type in candidateTypes)
            {
                if (!IsDescriptor(type, out TestModuleAttribute? attribute))
                {
                    continue;
                }

                matches.Add((attribute!.Order, attribute.ModuleId, type.Name, type));
            }

            ITestModuleDescriptor[] ordered =
            [
                .. matches
                    .OrderBy(m => m.Order)
                    .ThenBy(m => m.ModuleId, StringComparer.OrdinalIgnoreCase)
                    .ThenBy(m => m.Name, StringComparer.Ordinal)
                    .Select(m => (ITestModuleDescriptor)Activator.CreateInstance(m.Type)!),
            ];
            return ordered;
        }

        /// <summary>判定是否为可装配的模块描述符：具体类 + 实现契约 + 带标记 + 有参数化构造函数。</summary>
        private static bool IsDescriptor(Type type, out TestModuleAttribute? attribute)
        {
            attribute = null;

            if (type is not { IsClass: true, IsAbstract: false })
            {
                return false;
            }

            if (!typeof(ITestModuleDescriptor).IsAssignableFrom(type))
            {
                return false;
            }

            TestModuleAttribute? found = type.GetCustomAttribute<TestModuleAttribute>();
            if (found is null)
            {
                return false;
            }

            if (type.GetConstructor(Type.EmptyTypes) is null)
            {
                return false;
            }

            attribute = found;
            return true;
        }

        /// <summary>安全取程序集类型：部分类型加载失败时仅用已加载部分（插件依赖缺失不阻断启动，与工具扫描同策）。</summary>
        private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
        {
            ArgumentNullException.ThrowIfNull(assembly);
            try
            {
                return assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException ex)
            {
                return ex.Types.Where(t => t is not null).Select(t => t!)!;
            }
        }
    }
}
