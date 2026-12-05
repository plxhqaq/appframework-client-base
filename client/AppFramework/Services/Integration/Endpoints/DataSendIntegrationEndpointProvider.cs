using AppFramework.Module.Integration;

namespace AppFramework.Services.Integration.Endpoints;

/// <summary>内部数采端点声明（DataSend 直传，令牌换发后推送数据）。</summary>
public sealed class DataSendIntegrationEndpointProvider : IIntegrationEndpointProvider
{
    /// <inheritdoc />
    public IntegrationEndpointInfo Endpoint { get; } = new(
        IntegrationEndpointIds.DataSend,
        "INT_Endpoint_DataSend",
        "Http",
        [
            new IntegrationOperationInfo("Send", IntegrationApiCategory.Upload, "POST", "DataUrl"),
        ],
        SupportsModuleScopedSettings: false);
}
