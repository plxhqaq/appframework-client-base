using AppFramework.Module.Integration;

namespace AppFramework.Services.Integration;

/// <summary>
/// 按模块声明端点执行测试前校验：只运行与绑定端点匹配的校验器。
/// 未声明 <see cref="IntegrationUse.PreTestValidation"/> 的模块直接放行；
/// MesRelay 只服务四个电阻模块，其它模块声明 Mes（过漏站 TestPermit193）。
/// 单个端点内仍复用 <see cref="PreTestValidationPipeline"/> 的超时与 fail-closed 语义。
/// </summary>
public sealed class ModuleScopedPreTestValidation : IScanExternalValidation
{
    private readonly IntegrationBindingResolver _bindings;
    private readonly IReadOnlyList<IPreTestValidator> _validators;

    public ModuleScopedPreTestValidation(
        IntegrationBindingResolver bindings,
        IEnumerable<IPreTestValidator> validators)
    {
        _bindings = bindings ?? throw new ArgumentNullException(nameof(bindings));
        _validators = [.. (validators ?? []).Where(v => v is not null)];
    }

    /// <inheritdoc />
    public async Task<string?> ValidateAsync(
        string barcode,
        int stationNumber,
        string stationName,
        string moduleId,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> endpointIds = _bindings.GetEndpointIds(moduleId, IntegrationUse.PreTestValidation);
        if (endpointIds.Count == 0)
        {
            return null;
        }

        PreTestValidationRequest request = new(
            $"{stationNumber}#工位",
            stationName,
            barcode)
        {
            ModuleId = moduleId,
        };

        foreach (string endpointId in endpointIds)
        {
            IPreTestValidator[] scoped = _validators
                .Where(validator => validator is IIntegrationEndpointScopedValidator scopedValidator
                    && string.Equals(scopedValidator.EndpointId, endpointId, StringComparison.Ordinal))
                .ToArray();

            if (scoped.Length == 0)
            {
                // 声明了端点却没有校验实现属于装配错误，宁可停机也不静默放行。
                return $"{endpointId}: 模块 {moduleId} 声明的校验端点未注册校验实现";
            }

            PreTestValidationResult decision = await new PreTestValidationPipeline(scoped)
                .ValidateAsync(request, cancellationToken)
                .ConfigureAwait(false);

            if (!decision.IsPermitted)
            {
                return string.IsNullOrWhiteSpace(decision.ValidatorId)
                    ? decision.Message ?? string.Empty
                    : $"{decision.ValidatorId}: {decision.Message}";
            }
        }

        return null;
    }
}
