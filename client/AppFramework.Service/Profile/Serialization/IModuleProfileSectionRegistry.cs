// ============================================================================
//  文件：IModuleProfileSectionRegistry.cs
//  说明：模块档案段类型注册表的 DI 契约（G6-9 · B2 · 安全子集门面）。
//        把原先 DI 消费方（<see cref="Manager.ProfileManager"/>）对全局静态
//        <see cref="ModuleProfileSectionRegistry"/> 的硬编码，收窄为可注入、可 mock、可单测的接口。
//        ——本轮刻意采用「门面委托静态后端」而非「彻底去静态」：
//          静态 JSON 管线（<see cref="ModuleProfileSectionConverter"/> 挂在静态 ProfileJson.Options 上，
//          并被 UI 深拷贝等静态上下文调用）与 ProfileManager 构造期即 LoadAll 的时序耦合，
//          若强改 DI 实例注入会有「档案 ModuleSection 静默反序列化为 null（数据丢失）」的高运行时风险，
//          须留专门回归会话。故本接口的默认实现委托既有静态映射，保持单一事实源、行为逐字不变。
//        后续若要彻底去静态，仅需替换本接口实现 + 序列化管线的接线，DI 消费方（已依赖本接口）零改动。
// ============================================================================

using AppFramework.Service.Profile.Models;

namespace AppFramework.Service.Profile.Serialization
{
    /// <summary>
    /// 模块档案段类型注册表（ModuleId → <see cref="IModuleProfileSection"/> 实现类型）的 DI 契约。
    /// 供 DI 消费方（档案管理器）注入，替代对全局静态类的直接依赖。
    /// </summary>
    public interface IModuleProfileSectionRegistry
    {
        /// <summary>注册模块档案段类型（须实现 <see cref="IModuleProfileSection"/>）。</summary>
        void Register(string moduleId, Type sectionType);

        /// <summary>按 ModuleId 解析档案段类型，未注册返回 null。</summary>
        Type? Resolve(string? moduleId);

        /// <summary>模块是否已注册档案段类型。</summary>
        bool IsRegistered(string? moduleId);

        /// <summary>创建指定模块的默认档案段实例（未注册返回 null）。</summary>
        IModuleProfileSection? CreateDefaultSection(string? moduleId);

        /// <summary>已注册的全部 ModuleId（快照）。</summary>
        IReadOnlyCollection<string> RegisteredModuleIds { get; }
    }
}
