// ============================================================================
//  文件：TestModules.cs
//  说明：测试模块集中清单（组合根装配入口，与 HardwarePlugins 同构）。
//        G6-11（B3）：由「手动 new 逐个列举」改为「程序集扫描发现」。
//        分支裁剪（需求3）：模块程序集不再在宿主编译期引用（csproj 按 family 条件裁剪），
//        因此模块发现不能再依赖「using + 兜底数组」的类型触达，改为：
//          1) 扫描 AppContext.BaseDirectory 下 AppFramework.Module.*.UI.dll（安装包实际携带 = 权威清单）；
//          2) 合并入口程序集元数据引用中筛出的模块程序集（兼容旧路径，不触发装载）；
//          3) 仍零命中 → 按字符串名 Assembly.Load 兜底（字符串不产生编译期引用，裁剪后加载失败自动跳过）；
//        交 TestModuleDiscovery 发现并按 Order 升序产出（首项 = 默认模块，工位配置 ModuleId
//        为空的旧配置回退目标）。
//        宿主仍按清单逐个转写模块贡献的 DI 描述符（见 App.xaml.cs），并据此构造
//        ITestModuleRegistry 供编排层/主页/导航/档案页消费。
//        零命中守护：绝不允许把应用装成无模块空壳——记 Error 并抛出明确异常，
//        让「装错分支/载荷残缺」在启动时暴露，而不是静默运行。
// ============================================================================

using System.IO;
using System.Reflection;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Module;

namespace AppFramework.Extensions
{
    /// <summary>
    /// 宿主装载的全部测试模块（有序；顺序即默认模块优先级与侧栏模块页的组内次序）。
    /// </summary>
    public static class TestModules
    {
        /// <summary>模块程序集文件名通配（与各模块 UI 工程 AssemblyName 约定一致）。</summary>
        private const string ModuleAssemblyPattern = "AppFramework.Module.*.UI.dll";

        /// <summary>零命中兜底清单：按字符串名尝试装载（裁剪后不存在的自动跳过）。</summary>
        private static readonly string[] FallbackModuleAssemblyNames =
        [
            "AppFramework.Module.TorqueTest.UI",
            "AppFramework.Module.VirtualPosition.UI",
            "AppFramework.Module.HipotTest.UI",
            "AppFramework.Module.ServoPress.UI",
            "AppFramework.Module.InternalResistance.UI",
            "AppFramework.Module.InsulationResistance.UI",
            "AppFramework.Module.Capacitance.UI",
            "AppFramework.Module.EcgResistance.UI",
            "AppFramework.Module.RightWiperMotor.UI",
        ];

        /// <summary>集中清单（扫描装配；进程内计算一次并缓存）。</summary>
        public static IReadOnlyList<ITestModuleDescriptor> All { get; } = DiscoverAll();

        private static IReadOnlyList<ITestModuleDescriptor> DiscoverAll()
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<Assembly> candidates = [.. LoadFromOutputDirectory(seen), .. LoadReferenced(seen)];

            IReadOnlyList<ITestModuleDescriptor> discovered = TestModuleDiscovery.Discover([.. candidates]);
            if (discovered.Count == 0)
                discovered = TestModuleDiscovery.Discover([.. LoadByFallbackNames(seen, candidates)]);

            if (discovered.Count == 0)
            {
                const string message = "未发现任何测试模块，请检查分支安装包完整性（模块 DLL 缺失或 [TestModule] 标记异常）";
                AppLogger.Error(message, category: LogCategory.System);
                throw new InvalidOperationException(message);
            }

            // 发现结果只落 Debug：正常安装时它每个进程都一样，属启动细节；
            // 零命中守护已在上面用 Error + 异常暴露
            AppLogger.Debug($"测试模块扫描装配 {discovered.Count} 个：{string.Join(", ", discovered.Select(d => d.ModuleId))}", category: LogCategory.System);
            return discovered;
        }

        /// <summary>
        /// 1) 目录扫描：分支裁剪后安装包实际携带的模块 DLL 才是权威清单。
        /// 单文件加载失败（依赖缺失/损坏）只记日志跳过，不影响其它模块。
        /// </summary>
        private static IEnumerable<Assembly> LoadFromOutputDirectory(HashSet<string> seen)
        {
            string[] files;
            try
            {
                files = Directory.GetFiles(AppContext.BaseDirectory, ModuleAssemblyPattern, SearchOption.TopDirectoryOnly);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"扫描模块目录失败，退回程序集引用发现：{ex.Message}", category: LogCategory.System);
                yield break;
            }

            foreach (string file in files)
            {
                string expectedName = Path.GetFileNameWithoutExtension(file);
                if (!seen.Add(expectedName)) continue;

                Assembly? assembly = null;
                try
                {
                    assembly = Assembly.LoadFrom(file);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"加载模块程序集 {expectedName} 失败，跳过：{ex.Message}", category: LogCategory.System);
                }

                if (assembly is not null) yield return assembly;
            }
        }

        /// <summary>
        /// 2) 入口程序集引用发现（兼容旧路径）：只读元数据引用名，命中才 Assembly.Load。
        /// 裁剪后的 family 不引用其它模块工程，因此这里自然只命中本就该装的模块。
        /// </summary>
        private static IEnumerable<Assembly> LoadReferenced(HashSet<string> seen)
        {
            Assembly? entry = Assembly.GetEntryAssembly();
            if (entry is null) yield break;

            IReadOnlyList<AssemblyName> moduleNames =
                TestModuleDiscovery.SelectModuleAssemblyNames(entry.GetReferencedAssemblies());

            foreach (AssemblyName name in moduleNames)
            {
                if (name.Name is null || !seen.Add(name.Name)) continue;

                Assembly? assembly = null;
                try
                {
                    assembly = Assembly.Load(name);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"加载模块程序集 {name.FullName} 失败，跳过：{ex.Message}", category: LogCategory.System);
                }

                if (assembly is not null) yield return assembly;
            }
        }

        /// <summary>
        /// 3) 零命中兜底：按已知模块程序集名逐个尝试（字符串常量不产生编译期引用，
        /// 裁剪掉的模块在这里加载失败属预期，自动跳过）。
        /// </summary>
        private static List<Assembly> LoadByFallbackNames(HashSet<string> seen, List<Assembly> candidates)
        {
            foreach (string name in FallbackModuleAssemblyNames)
            {
                if (!seen.Add(name)) continue;

                try
                {
                    candidates.Add(Assembly.Load(name));
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"兜底加载模块程序集 {name} 失败（本分支未装属正常）：{ex.Message}", category: LogCategory.System);
                }
            }

            return candidates;
        }
    }
}
