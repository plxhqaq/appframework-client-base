// ============================================================================
//  文件：UploadRouter.cs
//  说明：按模块集成绑定派生上传通道约束（I3）。只有模块把某端点声明为
//        ResultUpload 且 UploadExclusive=true 时才收窄通道；未声明绑定或
//        非独占绑定的模块保持迁移前的全量/模块贡献行为（过渡期零改动）。
//        端点 → 上传通道的对应关系是宿主协议知识，不要求模块重复声明。
// ============================================================================

using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Module.Integration;
using AppFramework.Service.Upload;

namespace AppFramework.Module;

/// <summary>按绑定推导出的上传通道约束（只保留白名单语义；独占即白名单）。</summary>
/// <param name="AllowedChannelIds">允许上传的通道（空 = 该模块经绑定声明为不上传任何已知通道）</param>
public sealed record UploadRouteConstraint(IReadOnlyList<string> AllowedChannelIds);

/// <summary>
/// 上传路由：把模块的集成绑定翻译成上传通道约束。
/// <list type="bullet">
/// <item>没有 <see cref="IntegrationUse.ResultUpload"/> 绑定 → null（沿用模块贡献/全量，行为不变）</item>
/// <item>有 <see cref="ModuleIntegrationBinding.UploadExclusive"/> 绑定 → 只允许绑定端点映射到的通道</item>
/// <item>非独占的 ResultUpload 绑定 → 不额外收窄（该端点参与上传，但不排斥其它通道）</item>
/// </list>
/// </summary>
public sealed class UploadRouter
{
    /// <summary>内置端点对应的上传通道（Mes 覆盖结果上传与过站上报两条通道）。</summary>
    private static readonly Dictionary<string, string[]> EndpointChannels = new(StringComparer.Ordinal)
    {
        [IntegrationEndpointIds.Mes] = [UploadChannelIds.Mes, UploadChannelIds.MesSendValue],
        [IntegrationEndpointIds.MesRelay] = [UploadChannelIds.MesRelay],
    };

    private readonly IntegrationBindingResolver _bindings;

    public UploadRouter(IntegrationBindingResolver bindings)
    {
        _bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
    }

    /// <summary>解析模块的上传通道约束；无需收窄时返回 null。</summary>
    public UploadRouteConstraint? Resolve(string? moduleId)
    {
        List<string> allowed = [];
        bool exclusive = false;

        foreach (ModuleIntegrationBinding binding in _bindings.GetBindings(moduleId))
        {
            if (binding is null
                || (binding.Uses & IntegrationUse.ResultUpload) == 0
                || !binding.UploadExclusive)
            {
                continue;
            }

            exclusive = true;
            if (!EndpointChannels.TryGetValue(binding.EndpointId, out string[]? channels))
            {
                AppLogger.Warn(
                    $"模块 {moduleId} 声明的上传独占端点 \"{binding.EndpointId}\" 没有已知上传通道映射，已忽略",
                    "Upload",
                    category: LogCategory.External);
                continue;
            }

            foreach (string channel in channels)
            {
                if (!allowed.Contains(channel, StringComparer.OrdinalIgnoreCase))
                {
                    allowed.Add(channel);
                }
            }
        }

        return exclusive ? new UploadRouteConstraint(allowed) : null;
    }
}
