using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.Integration;

/// <summary>
/// 按模块声明的集成端点构造测试前校验流水线。
/// <para>
/// 存在的理由：模块描述符声明「只走 MesRelay」后，若仍注入组合根的全局
/// <see cref="PreTestValidationPipeline"/>，会连 MES 直连过漏站（TestPermit193）一起执行，
/// 与绑定声明矛盾，断网时还会双倍阻断。
/// </para>
/// <para>
/// 语义与 <c>ModuleScopedPreTestValidation</c> 保持一致：
/// 未声明 <see cref="IntegrationUse.PreTestValidation"/> 的模块返回 null（不做外部校验）；
/// 声明了端点却没有对应校验器时返回一条恒拒绝的流水线，保持 fail-closed；
/// 解析器缺失（模块脱离集成层单独运行）时回退全局流水线。
/// </para>
/// </summary>
public static class ScopedPreTestValidation
{
    /// <summary>按模块标识构造只含绑定端点校验器的流水线。</summary>
    public static PreTestValidationPipeline? Create(IServiceProvider provider, string moduleId)
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentException.ThrowIfNullOrWhiteSpace(moduleId);

        IntegrationBindingResolver? bindings = provider.GetService<IntegrationBindingResolver>();
        if (bindings is null)
        {
            return provider.GetService<PreTestValidationPipeline>();
        }

        IReadOnlyList<string> endpointIds = bindings.GetEndpointIds(moduleId, IntegrationUse.PreTestValidation);
        if (endpointIds.Count == 0)
        {
            return null;
        }

        IPreTestValidator[] registered =
        [
            .. provider.GetServices<IPreTestValidator>().Where(validator => validator is not null)
        ];

        List<IPreTestValidator> scoped = [];
        foreach (string endpointId in endpointIds)
        {
            IPreTestValidator[] matched =
            [
                .. registered.Where(validator => validator is IIntegrationEndpointScopedValidator scopedValidator
                    && string.Equals(scopedValidator.EndpointId, endpointId, StringComparison.Ordinal))
            ];
            scoped.AddRange(matched.Length > 0
                ? matched
                : [new MissingEndpointValidator(endpointId, moduleId)]);
        }

        return new PreTestValidationPipeline(scoped);
    }

    /// <summary>声明了端点却查不到校验实现时的占位校验器：宁可停机也不静默放行。</summary>
    private sealed class MissingEndpointValidator(string endpointId, string moduleId) : IPreTestValidator
    {
        public string ValidatorId => $"MISSING_{endpointId}";

        public bool IsEnabled => true;

        public Task<PreTestValidationResult> ValidateAsync(
            PreTestValidationRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(PreTestValidationResult.Reject(
                ValidatorId,
                "VALIDATOR_MISSING",
                $"模块 {moduleId} 声明的校验端点 {endpointId} 未注册校验实现"));
    }
}
