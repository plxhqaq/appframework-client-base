using AppFramework.Module.Integration;

namespace AppFramework.Services.Integration.Endpoints;

/// <summary>IoT 平台端点声明（监控上报 + 数采上报）。</summary>
public sealed class IoTIntegrationEndpointProvider : IIntegrationEndpointProvider
{
    /// <inheritdoc />
    public IntegrationEndpointInfo Endpoint { get; } = new(
        IntegrationEndpointIds.IoT,
        "INT_Endpoint_IoT",
        "Http",
        [
            new IntegrationOperationInfo("Monitor", IntegrationApiCategory.Upload, "POST", "MonitorUrl"),
            new IntegrationOperationInfo("DataCollect", IntegrationApiCategory.Upload, "POST", "DataCollectUrl"),
        ],
        SupportsModuleScopedSettings: false);
}
