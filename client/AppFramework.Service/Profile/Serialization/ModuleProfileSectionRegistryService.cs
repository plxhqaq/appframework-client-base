// ============================================================================
//  文件：ModuleProfileSectionRegistryService.cs
//  说明：IModuleProfileSectionRegistry 的默认 DI 实现（G6-9 · B2 · 安全子集门面）。
//        逐字委托既有静态 ModuleProfileSectionRegistry，令「DI 消费方经接口」与
//        「静态 JSON 管线经静态类」共享同一份映射（单一事实源），从而：
//          · ProfileManager 等 DI 消费方可注入、可 mock、可单测（本项收益）；
//          · 静态 converter / UI Clone 路径零改动，杜绝档案 ModuleSection 静默丢失（本轮不动它）。
//        彻底去静态属后续专门回归会话（见接口文件头说明与施工图）。
// ============================================================================

using AppFramework.Service.Profile.Models;

namespace AppFramework.Service.Profile.Serialization
{
    /// <summary>
    /// 委托静态 <see cref="ModuleProfileSectionRegistry"/> 的注册表 DI 门面（G6-9 · B2）。
    /// </summary>
    public sealed class ModuleProfileSectionRegistryService : IModuleProfileSectionRegistry
    {
        /// <inheritdoc />
        public void Register(string moduleId, Type sectionType) =>
            ModuleProfileSectionRegistry.Register(moduleId, sectionType);

        /// <inheritdoc />
        public Type? Resolve(string? moduleId) =>
            ModuleProfileSectionRegistry.Resolve(moduleId);

        /// <inheritdoc />
        public bool IsRegistered(string? moduleId) =>
            ModuleProfileSectionRegistry.IsRegistered(moduleId);

        /// <inheritdoc />
        public IModuleProfileSection? CreateDefaultSection(string? moduleId) =>
            ModuleProfileSectionRegistry.CreateDefaultSection(moduleId);

        /// <inheritdoc />
        public IReadOnlyCollection<string> RegisteredModuleIds =>
            ModuleProfileSectionRegistry.RegisteredModuleIds;
    }
}
