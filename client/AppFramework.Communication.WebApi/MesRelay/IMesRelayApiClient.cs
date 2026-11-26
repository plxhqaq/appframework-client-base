using AppFramework.Communication.WebApi.Common;
using AppFramework.Communication.WebApi.MesRelay.Models;

namespace AppFramework.Communication.WebApi.MesRelay;

public interface IMesRelayApiClient
{
    /// <summary>按 ModuleId 精确路由到该模块的 /UploadData/StartworkCheck；无 Token。</summary>
    Task<ApiResult<MesRelayUploadDataResponse>> StartworkCheckAsync(
        MesRelayStartworkCheckRequest request,
        string? moduleId,
        CancellationToken cancellationToken = default);

    /// <summary>按 ModuleId 精确路由到该模块的 /UploadData/Finishwork；无 Token。</summary>
    Task<ApiResult<MesRelayUploadDataResponse>> FinishworkAsync(
        MesRelayFinishworkRequest request,
        string? moduleId,
        CancellationToken cancellationToken = default);
}
