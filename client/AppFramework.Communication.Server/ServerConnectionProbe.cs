using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Platform.Client;
using Platform.Contracts;
using Platform.Contracts.Apps;

namespace AppFramework.Communication.Server;

/// <summary>服务器连接探测的失败分类（界面按类给可操作提示，原文细节另存 Detail）。</summary>
public enum ServerConnectionProbeFailure
{
    /// <summary>探测成功。</summary>
    None = 0,

    /// <summary>服务地址不是带 http/https 的绝对地址。</summary>
    InvalidUrl,

    /// <summary>应用 AppKey/ApiKey 未填，无法换 M2M 令牌。</summary>
    MissingCredentials,

    /// <summary>超时：地址/端口/网络不可达或服务器无响应。</summary>
    Timeout,

    /// <summary>服务器可达但凭据无效、应用停用或 API Key 未被授予设备权限集。</summary>
    Unauthorized,

    /// <summary>服务器可达但返回 5xx / 依赖故障。</summary>
    ServerError,

    /// <summary>网络层失败（连接被拒绝、DNS 解析失败等）。</summary>
    Network,

    /// <summary>其它拒绝或本地异常。</summary>
    Rejected,
}

/// <summary>一次服务器连接探测的结果。</summary>
/// <param name="Success">是否成功换到 M2M 令牌。</param>
/// <param name="Failure">失败分类；成功时为 <see cref="ServerConnectionProbeFailure.None"/>。</param>
/// <param name="Detail">服务端/运行时的原始说明，失败时用于现场排障。</param>
/// <param name="ApiCode">平台业务错误码（有则给出）。</param>
/// <param name="HttpStatus">HTTP 状态码（有则给出）。</param>
/// <param name="TokenExpiresAt">令牌到期时间（成功时给出）。</param>
public sealed record ServerConnectionProbeResult(
    bool Success,
    ServerConnectionProbeFailure Failure,
    string Detail,
    int? ApiCode = null,
    int? HttpStatus = null,
    DateTimeOffset? TokenExpiresAt = null)
{
    public static ServerConnectionProbeResult Ok(DateTimeOffset expiresAt) =>
        new(true, ServerConnectionProbeFailure.None, string.Empty, TokenExpiresAt: expiresAt);

    public static ServerConnectionProbeResult Fail(
        ServerConnectionProbeFailure failure,
        string detail = "",
        int? apiCode = null,
        int? httpStatus = null) =>
        new(false, failure, detail, apiCode, httpStatus);
}

/// <summary>
/// 服务器连接探测：用现场输入的地址与设备凭据按网关同口径换一次 M2M 令牌，
/// 只验证「服务器可达 + 凭据有效且被授予设备权限集」，不写网关状态、不占用网关令牌缓存。
/// </summary>
public static class ServerConnectionProbe
{
    /// <summary>默认超时：现场排错宁可早报错，不要让人盯着转圈。</summary>
    public const int DefaultTimeoutSeconds = 15;

    /// <summary>按默认超时探测（不抛：所有失败都落到 <see cref="ServerConnectionProbeResult.Failure"/>）。</summary>
    public static Task<ServerConnectionProbeResult> TestAsync(
        ServerConnectionSettings settings,
        CancellationToken cancellationToken = default) =>
        TestAsync(settings, ServerGateway.CreatePlatformClient, DefaultTimeoutSeconds, cancellationToken);

    internal static async Task<ServerConnectionProbeResult> TestAsync(
        ServerConnectionSettings settings,
        Func<ServerClientOptions, PlatformClient> platformFactory,
        int timeoutSeconds,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(platformFactory);

        ServerClientOptions opt = ServerClientOptions.From(settings);
        if (opt.BaseUri is null)
        {
            return ServerConnectionProbeResult.Fail(ServerConnectionProbeFailure.InvalidUrl, settings.BaseUrl);
        }

        if (!opt.HasCredentials)
        {
            return ServerConnectionProbeResult.Fail(ServerConnectionProbeFailure.MissingCredentials);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(timeoutSeconds, 3, 120)));
        try
        {
            using PlatformClient platform = platformFactory(opt);
            M2MTokenResponse issued = await platform
                .RequestServiceTokenAsync(opt.AppKey, opt.ApiKey, ServerGateway.DeviceScopes, timeoutCts.Token)
                .ConfigureAwait(false);
            return ServerConnectionProbeResult.Ok(issued.ExpiresAt);
        }
        catch (PlatformClientException ex)
        {
            return ServerConnectionProbeResult.Fail(Classify(ex), ex.Message, (int)ex.Code, ex.StatusCode);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ServerConnectionProbeResult.Fail(ServerConnectionProbeFailure.Timeout);
        }
        catch (HttpRequestException ex)
        {
            return ServerConnectionProbeResult.Fail(ServerConnectionProbeFailure.Network, ex.Message);
        }
        catch (Exception ex)
        {
            return ServerConnectionProbeResult.Fail(ServerConnectionProbeFailure.Rejected, ex.Message);
        }
    }

    private static ServerConnectionProbeFailure Classify(PlatformClientException ex)
    {
        if (ex.StatusCode is 401 or 403)
        {
            return ServerConnectionProbeFailure.Unauthorized;
        }

        if (ex.Code is ApiErrorCode.Unauthorized or ApiErrorCode.Forbidden
            or ApiErrorCode.AppsNotFound or ApiErrorCode.AppsDisabled
            or ApiErrorCode.AppsApiKeyInvalid or ApiErrorCode.AppsApiKeyExpired
            or ApiErrorCode.AppsApiKeyRevoked or ApiErrorCode.AppsApiKeyNotFound
            or ApiErrorCode.AppsApiKeyScopeDenied or ApiErrorCode.AppsApiKeyScopeUnknown)
        {
            return ServerConnectionProbeFailure.Unauthorized;
        }

        if (ex.StatusCode >= 500
            || ex.Code is ApiErrorCode.ServiceUnavailable or ApiErrorCode.DependencyFailure)
        {
            return ServerConnectionProbeFailure.ServerError;
        }

        return ServerConnectionProbeFailure.Rejected;
    }
}
