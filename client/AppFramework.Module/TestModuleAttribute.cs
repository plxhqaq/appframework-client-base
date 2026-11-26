// ============================================================================
//  文件：TestModuleAttribute.cs
//  说明：测试模块扫描装配标记（G6-11 · B3）。仿已验证的数据处理工具程序集扫描
//        （AddDataProcessingToolsFromAssembly），把「新增测试模块要改集中清单」
//        降为「实现 ITestModuleDescriptor + 打上本特性 + App 引用该模块 UI 工程」。
//        宿主用 <see cref="TestModuleDiscovery"/> 扫带本特性且实现描述符契约的具体类，
//        按 Order 升序构造清单（首项 = 默认模块，取最小 Order）。
//        ModuleId 与描述符的 <see cref="IModuleIdentity.ModuleId"/> 一致，扫描时作交叉断言，
//        避免 id 漂移；类型实例化仍走描述符自身的参数化构造函数。
// ============================================================================

namespace AppFramework.Module
{
    /// <summary>
    /// 标记一个 <see cref="ITestModuleDescriptor"/> 实现类参与组合根的程序集扫描装配（G6-11）。
    /// </summary>
    [AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
    public sealed class TestModuleAttribute : Attribute
    {
        /// <param name="moduleId">模块唯一标识（须与描述符 <see cref="IModuleIdentity.ModuleId"/> 一致）。</param>
        public TestModuleAttribute(string moduleId)
        {
            ModuleId = moduleId ?? throw new ArgumentNullException(nameof(moduleId));
        }

        /// <summary>模块唯一标识（扫描装配的稳定键）。</summary>
        public string ModuleId { get; }

        /// <summary>
        /// 清单排序号（升序）。首项 = 默认模块（工位配置 ModuleId 为空的旧配置回退目标），取最小 Order。
        /// 相同 Order 时以 <see cref="ModuleId"/> 作次键稳定排序，杜绝程序集/反射顺序带来的漂移。
        /// </summary>
        public int Order { get; set; }
    }
}
