// ============================================================================
//  文件：IntegrationHttpExecutor.cs
//  说明：外部接口 HTTP 调用的统一执行器。收口「构造请求 → 发送 → 归一化 → 日志」
//        四段，端点差异（认证头、业务成功判定、提示提取）仍由调用方以参数表达。
//        迁移约束：与各客户端原实现逐字段等价，不改变超时、报文、头与判定语义；
//        唯一新增的是带端点/操作/模块/SN/主机/耗时的统一诊断日志。
// ============================================================================

using System.Diagnostics;
using System.Text;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.WebApi.Common;

/// <summary>
/// 一次外部接口调用：端点与操作标识、请求方法/地址、JSON 报文、认证头与超时。
/// </summary>
/// <param name="EndpointId">端点标识（如 Mes / IoT / DataSend），用于诊断与日志聚合</param>
/// <param name="OperationKey">操作标识（如 SendValue / TestPermit / Token）</param>
/// <param name="Method">HTTP 方法</param>
/// <param name="Url">完整请求地址；日志只记录主机，不记录查询串</param>
/// <param name="JsonBody">JSON 请求体；null/空表示无请求体</param>
/// <param name="Headers">附加请求头（Token、appid 等）；null = 不附加</param>
/// <param name="TimeoutSeconds">单次调用超时（秒）；小于等于 0 时按默认 30 秒</param>
/// <param name="ModuleId">测试模块标识；不区分模块的端点可留空</param>
/// <param name="SerialNumber">产品序列号；仅用于日志定位，可留空</param>
internal sealed record IntegrationHttpCall(
    string EndpointId,
    string OperationKey,
    HttpMethod Method,
    string Url,
    string? JsonBody = null,
    IReadOnlyDictionary<string, string>? Headers = null,
    int TimeoutSeconds = 30,
    string? ModuleId = null,
    string? SerialNumber = null);

/// <summary>
/// 外部接口通用执行器。使用所属客户端注入的 <see cref="HttpClient"/>，
/// 沿用 <see cref="WebApiHttp"/> 的超时、传输失败归一化与响应解析语义。
/// </summary>
internal sealed class IntegrationHttpExecutor
{
    /// <summary>统一日志来源；与 WebApiHttp 共用，便于单一维度检索外部调用。</summary>
    public const string LogSource = WebApiHttp.LogSource;

    private readonly HttpClient _httpClient;

    public IntegrationHttpExecutor(HttpClient httpClient)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
    }

    /// <summary>
    /// 发送请求并归一化为 <see cref="ApiResult{TResponse}"/>。
    /// 调用方主动取消时抛 <see cref="OperationCanceledException"/>；传输失败不抛出。
    /// </summary>
    public async Task<ApiResult<TResponse>> SendAsync<TResponse>(
        IntegrationHttpCall call,
        Func<TResponse, bool>? isBusinessSuccess = null,
        Func<TResponse, string?>? businessMessage = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(call);

        Stopwatch stopwatch = Stopwatch.StartNew();
        using HttpRequestMessage request = BuildRequest(call);
        RawHttpResponse raw = await WebApiHttp
            .SendAsync(_httpClient, request, WebApiHttp.ResolveTimeout(call.TimeoutSeconds), cancellationToken)
            .ConfigureAwait(false);

        ApiResult<TResponse> result = WebApiHttp.ToResult(raw, isBusinessSuccess, businessMessage);
        ReportOutcome(call, result, stopwatch.Elapsed);
        return result;
    }

    /// <summary>
    /// 构造请求。报文存在时以 UTF-8 JSON 发送；请求头仅做 TryAddWithoutValidation，
    /// 与迁移前各客户端的写法一致。
    /// </summary>
    internal static HttpRequestMessage BuildRequest(IntegrationHttpCall call)
    {
        HttpRequestMessage request = new(call.Method, call.Url);
        if (!string.IsNullOrEmpty(call.JsonBody))
        {
            request.Content = new StringContent(call.JsonBody, Encoding.UTF8, "application/json");
        }

        if (call.Headers is not null)
        {
            foreach ((string name, string value) in call.Headers)
            {
                if (!string.IsNullOrEmpty(value))
                {
                    request.Headers.TryAddWithoutValidation(name, value);
                }
            }
        }

        return request;
    }

    /// <summary>
    /// 落统一诊断日志：端点、操作、模块、SN、主机、结果与耗时。
    /// 逐次成功保持 Debug（与传输层一致）；失败细节仍由调用方按业务语义记录，避免重复报错。
    /// </summary>
    private static void ReportOutcome<TResponse>(
        IntegrationHttpCall call,
        ApiResult<TResponse> result,
        TimeSpan elapsed)
    {
        string outcome = result.IsSuccess
            ? $"成功(HTTP {result.StatusCode})"
            : $"失败(HTTP {result.StatusCode}，{result.Message})";

        AppLogger.Debug(
            $"外部接口 {call.EndpointId}/{call.OperationKey} → {outcome}；"
            + $"ModuleId={Describe(call.ModuleId)}，SN={Describe(call.SerialNumber)}，"
            + $"主机={DescribeHost(call.Url)}，耗时={(int)elapsed.TotalMilliseconds}ms",
            LogSource,
            category: LogCategory.External);
    }

    private static string Describe(string? value) =>
        string.IsNullOrWhiteSpace(value) ? "(未提供)" : value;

    private static string DescribeHost(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ? uri.Host : "(未配置)";
}
