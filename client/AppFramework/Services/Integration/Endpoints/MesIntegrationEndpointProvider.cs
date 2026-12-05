using AppFramework.Module.Integration;

namespace AppFramework.Services.Integration.Endpoints;

/// <summary>MES 直连接口端点声明（过漏站 TestPermit193 / 过站上报 / 结果上传）。</summary>
public sealed class MesIntegrationEndpointProvider : IIntegrationEndpointProvider
{
    /// <inheritdoc />
    public IntegrationEndpointInfo Endpoint { get; } = new(
        IntegrationEndpointIds.Mes,
        "INT_Endpoint_Mes",
        "Http",
        [
            new IntegrationOperationInfo("TestPermit", IntegrationApiCategory.Validation, "POST", "/TestPermit193"),
            new IntegrationOperationInfo("SendValues", IntegrationApiCategory.Upload, "POST", "/SyncSNCheckResult"),
            new IntegrationOperationInfo("TestUpload", IntegrationApiCategory.Upload, "POST", "/TestUpload193"),
        ],
        SupportsModuleScopedSettings: false);
}
