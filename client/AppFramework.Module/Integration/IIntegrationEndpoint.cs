// ============================================================================
//  文件：IIntegrationEndpoint.cs
//  说明：外部集成端点的纯描述契约（描述与执行分离）。
//        端点「是什么」（标识/协议/操作表）由 Provider 声明，目录汇总后供路由与
//        诊断页使用；怎么发、怎么重试、怎么记日志仍由执行器统一负责。
// ============================================================================

namespace AppFramework.Module.Integration;

/// <summary>内置端点标识常量（自定义厂商端点可自行扩展，不受限于此）。</summary>
public static class IntegrationEndpointIds
{
    /// <summary>MES 直连接口（过漏站 TestPermit193、过站上报、结果上传）。</summary>
    public const string Mes = "Mes";

    /// <summary>MES 中转站 UploadData（开工检查 + 完工上传，仅四个电阻模块）。</summary>
    public const string MesRelay = "MesRelay";

    /// <summary>IoT 平台接口（监控上报 + 数采上报）。</summary>
    public const string IoT = "IoT";

    /// <summary>内部数采接口（DataSend 直传）。</summary>
    public const string DataSend = "DataSend";
}

/// <summary>端点下的单个操作（如 MES 的过漏站校验、结果上传）。</summary>
/// <param name="OperationKey">操作标识（如 "TestPermit" / "StartworkCheck"）</param>
/// <param name="Category">用途分类（校验/上传/取数）</param>
/// <param name="Method">HTTP 方法（"GET" / "POST"）</param>
/// <param name="Path">相对路径或完整 URL 模板</param>
public sealed record IntegrationOperationInfo(
    string OperationKey,
    IntegrationApiCategory Category,
    string Method,
    string Path);

/// <summary>外部集成端点描述。</summary>
/// <param name="EndpointId">端点标识（如 "Mes" / "MesRelay"）</param>
/// <param name="DisplayNameKey">显示名国际化资源键</param>
/// <param name="Protocol">协议（"Http" / "Mqtt"）</param>
/// <param name="Operations">操作表</param>
/// <param name="SupportsModuleScopedSettings">是否支持按模块独立配置（如 MesRelay）</param>
public sealed record IntegrationEndpointInfo(
    string EndpointId,
    string DisplayNameKey,
    string Protocol,
    IReadOnlyList<IntegrationOperationInfo> Operations,
    bool SupportsModuleScopedSettings);

/// <summary>单个厂商的端点声明（每个厂商一个实现，由组合根注册）。</summary>
public interface IIntegrationEndpointProvider
{
    /// <summary>端点描述。</summary>
    IntegrationEndpointInfo Endpoint { get; }
}

/// <summary>端点目录：汇总全部已注册 Provider 的端点描述，供路由/绑定/诊断页查询。</summary>
public interface IIntegrationEndpointCatalog
{
    /// <summary>全部端点（注册顺序）。</summary>
    IReadOnlyList<IntegrationEndpointInfo> Endpoints { get; }

    /// <summary>按标识精确查找；未知返回 null。</summary>
    IntegrationEndpointInfo? Find(string endpointId);
}

/// <summary>默认端点目录实现（组合根注册为单例）。</summary>
public sealed class IntegrationEndpointCatalog : IIntegrationEndpointCatalog
{
    private readonly IReadOnlyList<IntegrationEndpointInfo> _endpoints;
    private readonly Dictionary<string, IntegrationEndpointInfo> _byId;

    public IntegrationEndpointCatalog(IEnumerable<IIntegrationEndpointProvider> providers)
    {
        ArgumentNullException.ThrowIfNull(providers);

        _endpoints = providers
            .Where(provider => provider is not null)
            .Select(provider => provider.Endpoint)
            .Where(endpoint => endpoint is not null)
            .ToList();

        _byId = new Dictionary<string, IntegrationEndpointInfo>(StringComparer.Ordinal);
        foreach (IntegrationEndpointInfo endpoint in _endpoints)
        {
            _byId[endpoint.EndpointId] = endpoint;
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<IntegrationEndpointInfo> Endpoints => _endpoints;

    /// <inheritdoc />
    public IntegrationEndpointInfo? Find(string endpointId)
        => !string.IsNullOrEmpty(endpointId) && _byId.TryGetValue(endpointId, out IntegrationEndpointInfo? endpoint)
            ? endpoint
            : null;
}
