using AppFramework.Module.Integration;

namespace AppFramework.Services.Integration.Endpoints;

/// <summary>MES 中转站 UploadData 端点声明（开工检查 + 完工上传，仅四个电阻模块）。</summary>
public sealed class MesRelayIntegrationEndpointProvider : IIntegrationEndpointProvider
{
    /// <inheritdoc />
    public IntegrationEndpointInfo Endpoint { get; } = new(
        IntegrationEndpointIds.MesRelay,
        "INT_Endpoint_MesRelay",
        "Http",
        [
            new IntegrationOperationInfo("StartworkCheck", IntegrationApiCategory.Validation, "POST", "/UploadData/StartworkCheck"),
            new IntegrationOperationInfo("Finishwork", IntegrationApiCategory.Upload, "POST", "/UploadData/Finishwork"),
        ],
        SupportsModuleScopedSettings: true);
}
