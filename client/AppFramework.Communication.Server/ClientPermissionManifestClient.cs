using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AppFramework.Communication.Server.Compatibility;
using Platform.Contracts;
using Platform.Contracts.Apps;

namespace AppFramework.Communication.Server;

internal enum PermissionManifestUploadOutcome
{
    Locked,
    AlreadyLocked,
    InvalidManifest,
    Unauthorized,
    NotFound,
    Transient,
}

internal readonly record struct PermissionManifestUploadResult(
    PermissionManifestUploadOutcome Outcome,
    int? Code,
    string? Message);

/// <summary>
/// M2.1 应用权限清单上报客户端：<c>PUT /api/v1/apps/{appKey}/permissions</c>，整表替换、成功后平台自动锁定。
/// 只在换到 M2M 令牌且平台报告未锁定时由 <see cref="ServerGateway"/> 调用；失败以结果对象表达，不抛。
/// </summary>
internal sealed class ClientPermissionManifestClient
{
    private readonly HttpClient _http;

    public ClientPermissionManifestClient(HttpClient http)
    {
        _http = http ?? throw new ArgumentNullException(nameof(http));
    }

    public async Task<PermissionManifestUploadResult> UploadAsync(
        Uri baseUri,
        string appKey,
        string accessToken,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(baseUri);
        ArgumentException.ThrowIfNullOrWhiteSpace(appKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(accessToken);

        using var request = new HttpRequestMessage(HttpMethod.Put, BuildEndpoint(baseUri, appKey))
        {
            Content = JsonContent.Create(
                ClientPermissionManifestCatalog.BuildReplaceRequest(),
                options: JsonSerializerOptions.Web),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        using HttpResponseMessage response = await _http
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        ApiResult<AppPermissionManifestDto>? envelope = null;
        try
        {
            envelope = await response.Content
                .ReadFromJsonAsync<ApiResult<AppPermissionManifestDto>>(JsonSerializerOptions.Web, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (JsonException)
        {
            // 401/403/网关错误可能没有平台信封，分类回退到 HTTP 状态。
        }
        catch (NotSupportedException)
        {
            // 非 JSON 内容同上。
        }

        return Classify(response.StatusCode, envelope);
    }

    private static Uri BuildEndpoint(Uri baseUri, string appKey)
    {
        string authority = baseUri.GetLeftPart(UriPartial.Authority);
        return new Uri($"{authority}/api/v1/apps/{Uri.EscapeDataString(appKey)}/permissions", UriKind.Absolute);
    }

    private static PermissionManifestUploadResult Classify(
        HttpStatusCode status,
        ApiResult<AppPermissionManifestDto>? envelope)
    {
        int? code = envelope?.Code;

        if (envelope is { IsSuccess: true })
        {
            return new(PermissionManifestUploadOutcome.Locked, code, envelope.Message);
        }

        if (code == (int)ApiErrorCode.AppsPermissionManifestLocked)
        {
            return new(PermissionManifestUploadOutcome.AlreadyLocked, code, envelope?.Message);
        }

        if (code == (int)ApiErrorCode.AppsPermissionManifestInvalid)
        {
            return new(PermissionManifestUploadOutcome.InvalidManifest, code, envelope?.Message);
        }

        if (status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return new(PermissionManifestUploadOutcome.Unauthorized, code ?? (int)status, envelope?.Message);
        }

        if (status == HttpStatusCode.NotFound)
        {
            return new(PermissionManifestUploadOutcome.NotFound, code ?? (int)status, envelope?.Message);
        }

        return new(PermissionManifestUploadOutcome.Transient, code ?? (int)status, envelope?.Message);
    }
}
