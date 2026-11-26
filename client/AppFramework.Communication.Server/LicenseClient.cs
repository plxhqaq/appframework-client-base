using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using PlatformLicenseStatusEnvelope = global::Platform.Contracts.ApiResult<global::Platform.Contracts.Licensing.LicenseStatusResponse>;
using PlatformLicenseStatusRequest = global::Platform.Contracts.Licensing.LicenseStatusRequest;
using PlatformLicenseStatusResponse = global::Platform.Contracts.Licensing.LicenseStatusResponse;

namespace AppFramework.Communication.Server;

/// <summary>
/// 软件授权 REST 客户端（在线校验，对接平台 <c>/api/v1/client/licensing/status</c>）。
/// <para>
/// 与 <see cref="UpdateClient"/>/<see cref="BackupClient"/>/<see cref="DocumentClient"/> 同构：鉴权复用
/// <see cref="IServerGateway.GetAccessTokenAsync"/> 的 M2M 服务令牌，端点基于 <see cref="IServerGateway.RestBaseUri"/>；
/// 离线/未取到令牌/被拒一律返回可判定结果，**不抛**。这里只搬字节：验签、宽限换算、时钟锚点全部由
/// App 层 <c>LicenseService</c> 负责，本层不缓存任何状态。
/// </para>
/// <para>
/// 产品键取 <see cref="AppBranchIdentity.Current"/>（与平台授权产品命名表一致：<c>full</c>/<c>full-lic</c> …），
/// 机器码由 <see cref="DeviceIdentityProvider"/> 提供（与服务端注册、离线码绑定同源）。
/// </para>
/// <para>
/// 本文件在 <c>LicenseGuard=false</c> 时被 csproj 整文件排除（物理裁剪），所以内部不写 <c>#if</c>。
/// </para>
/// </summary>
public sealed class LicenseClient
{
    private const string Source = "LicenseClient";
    private const string StatusPath = "/api/v1/client/licensing/status";

    /// <summary>校验请求的超时上限：网络异常时不能拖慢启动（调用链在启动画面里同步等待）。</summary>
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { PropertyNameCaseInsensitive = true };

    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly IServerGateway _gateway;
    private readonly DeviceIdentityProvider? _identity;
    private readonly string? _machineCodeOverride;
    private readonly string? _productKeyOverride;
    private readonly HttpClient _http;

    public LicenseClient(IServerGateway gateway, DeviceIdentityProvider identity)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _identity = identity ?? throw new ArgumentNullException(nameof(identity));
        _http = Http;
    }

    /// <summary>测试接缝：直接给定机器码/产品键与桩 HttpClient，避免 WMI 采集与真实网络。</summary>
    internal LicenseClient(IServerGateway gateway, string machineCode, string productKey, HttpClient? http)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _machineCodeOverride = machineCode ?? throw new ArgumentNullException(nameof(machineCode));
        _productKeyOverride = productKey ?? throw new ArgumentNullException(nameof(productKey));
        _http = http ?? Http;
    }

    /// <summary>本机机器码（离线授权码的绑定依据，也是客户报给供应商的那串码）。</summary>
    public string MachineCode => _identity?.MachineCode ?? _machineCodeOverride!;

    /// <summary>本机产品键（平台按产品签发授权；带授权变体为 <c>{family}-lic</c>）。
    /// 设置页 Site 级覆盖优先，留空回退安装包内嵌的编译期产品身份。</summary>
    public string ProductKey => _productKeyOverride ?? ReadConfiguredProductKey() ?? AppBranchIdentity.Current;

    private static string? ReadConfiguredProductKey()
    {
        try
        {
            string productKey = (ConfigManager.Instance.Get<ServerConnectionSettings>().ProductKey ?? string.Empty).Trim();
            return productKey.Length > 0 ? productKey : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// 查询本机授权状态。<paramref name="cancellationToken"/> 用于整体取消，
    /// 内部另叠加 <see cref="RequestTimeout"/> 上限，二者取先到者。
    /// </summary>
    public async Task<LicenseQueryResult> GetStatusAsync(CancellationToken cancellationToken = default)
    {
        Uri? baseUri = _gateway.RestBaseUri;
        if (baseUri is null)
        {
            return LicenseQueryResult.Unreachable("服务器未连接（请检查服务器连接设置）。");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(RequestTimeout);

        try
        {
            string? token = await _gateway.GetAccessTokenAsync(timeout.Token).ConfigureAwait(false);
            if (token is null)
            {
                return LicenseQueryResult.Unreachable("未获取到服务端访问令牌（请检查服务器连接与设备账号）。");
            }

            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(baseUri, StatusPath))
            {
                Content = JsonContent.Create(
                    new PlatformLicenseStatusRequest(ProductKey, MachineCode), options: Json)
            };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using HttpResponseMessage resp = await _http.SendAsync(message, timeout.Token).ConfigureAwait(false);

            // 平台业务失败也是带信封的 JSON（如 404 + 业务码 300「产品 torque-lic 不存在」）：
            // 先解析再判状态，现场日志才能看到“产品键建错/未建”而不是一句 HTTP 404。
            PlatformLicenseStatusEnvelope? result = null;
            try
            {
                result = await resp.Content.ReadFromJsonAsync<PlatformLicenseStatusEnvelope>(Json, timeout.Token).ConfigureAwait(false);
            }
            catch (JsonException)
            {
                // 反代/网关错误页不是平台信封：退回按 HTTP 状态码描述
            }
            catch (NotSupportedException)
            {
                // 非 JSON 内容类型（如 nginx 的 text/html 404）同上
            }

            if (result is not { IsSuccess: true, Data: not null })
            {
                string reason = result?.Message
                    ?? $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}".TrimEnd();
                return LicenseQueryResult.Unreachable(reason);
            }

            return new LicenseQueryResult(true, result.Data, result.Data.ServerTime, null);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 内层超时（非调用方取消）按“网络不可达”处理：启动不能被网络拖住
            return LicenseQueryResult.Unreachable("授权校验超时（网络不可用）。");
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"在线授权校验失败：{ex.Message}", Source, category: LogCategory.External);
            return LicenseQueryResult.Unreachable(ex.Message);
        }
    }
}

/// <summary>
/// 在线校验结果。<see cref="Reachable"/> 为 false 表示没拿到可判定的服务端答复
/// （离线/超时/鉴权失败），调用方应回退到缓存快照或离线授权码推算。
/// <see cref="Response"/> 里的快照必须由 <see cref="PlatformLicenseContractAdapter"/> 用内置公钥验签后才可信，
/// <c>TrustedKeys</c> 一律忽略。
/// </summary>
public sealed record LicenseQueryResult(
    bool Reachable,
    PlatformLicenseStatusResponse? Response,
    DateTimeOffset ServerTimeUtc,
    string? Message)
{
    public static LicenseQueryResult Unreachable(string message) =>
        new(false, null, DateTimeOffset.MinValue, message);
}
