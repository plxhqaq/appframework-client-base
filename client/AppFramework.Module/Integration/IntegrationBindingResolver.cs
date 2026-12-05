// ============================================================================
//  文件：IntegrationBindingResolver.cs
//  说明：模块 → 端点绑定的只读解析器。模块列表唯一来源是 ITestModuleRegistry，
//        未注册/未声明的模块返回空集合（绝不回退到其它模块的绑定）。
// ============================================================================

namespace AppFramework.Module.Integration;

/// <summary>按模块注册表解析集成绑定（组合根注册为单例）。</summary>
public sealed class IntegrationBindingResolver
{
    private readonly ITestModuleRegistry _registry;

    public IntegrationBindingResolver(ITestModuleRegistry registry)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
    }

    /// <summary>模块显示名资源键；未知模块返回 null。</summary>
    public string? GetDisplayNameKey(string? moduleId)
        => string.IsNullOrWhiteSpace(moduleId) ? null : _registry.Get(moduleId)?.DisplayNameKey;

    /// <summary>模块声明的绑定；未知模块返回空集合。</summary>
    public IReadOnlyList<ModuleIntegrationBinding> GetBindings(string? moduleId)
    {
        if (string.IsNullOrWhiteSpace(moduleId) || _registry.Get(moduleId) is not { } module)
        {
            return [];
        }

        return module.IntegrationBindings ?? [];
    }

    /// <summary>模块在某用途下绑定的端点标识（去重、保持声明顺序）。</summary>
    public IReadOnlyList<string> GetEndpointIds(string? moduleId, IntegrationUse use)
    {
        List<string> endpointIds = [];
        foreach (ModuleIntegrationBinding binding in GetBindings(moduleId))
        {
            if (binding is null
                || (binding.Uses & use) == 0
                || string.IsNullOrWhiteSpace(binding.EndpointId)
                || endpointIds.Contains(binding.EndpointId, StringComparer.Ordinal))
            {
                continue;
            }

            endpointIds.Add(binding.EndpointId);
        }

        return endpointIds;
    }

    /// <summary>绑定某端点且包含指定用途的模块标识（注册表顺序）。</summary>
    public IReadOnlyList<string> GetModuleIds(string endpointId, IntegrationUse use)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
        {
            return [];
        }

        List<string> moduleIds = [];
        foreach (ITestModuleDescriptor module in _registry.Modules)
        {
            if (module.IntegrationBindings is not { } bindings)
            {
                continue;
            }

            bool bound = bindings.Any(binding => binding is not null
                && (binding.Uses & use) != 0
                && string.Equals(binding.EndpointId, endpointId, StringComparison.Ordinal));
            if (bound)
            {
                moduleIds.Add(module.ModuleId);
            }
        }

        return moduleIds;
    }
}
