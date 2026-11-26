using System.Collections.Concurrent;
using AppFramework.Service.Profile.Models;

namespace AppFramework.Service.Profile.Serialization
{
    /// <summary>
    /// 模块档案段类型注册表：ModuleId → <see cref="IModuleProfileSection"/> 实现类型。
    /// 由各测试模块在启动装配时注册（描述符 RegisterServices 内调用 <see cref="Register"/>），
    /// 供 <see cref="ModuleProfileSectionConverter"/> 多态反序列化解析、
    /// 以及 <see cref="Profile.Manager.ProfileManager"/> 校验档案归属模块 / 新建默认段。
    /// 类型不落 JSON，仅以 ModuleId 作判别器。
    /// </summary>
    public static class ModuleProfileSectionRegistry
    {
        private static readonly ConcurrentDictionary<string, Type> Map = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>注册模块档案段类型（须实现 <see cref="IModuleProfileSection"/>）。</summary>
        public static void Register(string moduleId, Type sectionType)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);
            ArgumentNullException.ThrowIfNull(sectionType);
            if (!typeof(IModuleProfileSection).IsAssignableFrom(sectionType))
            {
                throw new ArgumentException($"{sectionType.Name} 未实现 {nameof(IModuleProfileSection)}", nameof(sectionType));
            }

            Map[moduleId] = sectionType;
        }

        /// <summary>按 ModuleId 解析档案段类型，未注册返回 null。</summary>
        public static Type? Resolve(string? moduleId) =>
            string.IsNullOrWhiteSpace(moduleId) ? null : Map.GetValueOrDefault(moduleId);

        /// <summary>模块是否已注册档案段类型。</summary>
        public static bool IsRegistered(string? moduleId) =>
            !string.IsNullOrWhiteSpace(moduleId) && Map.ContainsKey(moduleId);

        /// <summary>创建指定模块的默认档案段实例（未注册返回 null）。</summary>
        public static IModuleProfileSection? CreateDefaultSection(string? moduleId)
        {
            Type? type = Resolve(moduleId);
            return type is null ? null : (IModuleProfileSection?)Activator.CreateInstance(type);
        }

        /// <summary>已注册的全部 ModuleId（快照）。</summary>
        public static IReadOnlyCollection<string> RegisteredModuleIds => Map.Keys.ToArray();
    }
}
