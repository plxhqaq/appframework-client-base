using System.Runtime.InteropServices;
using AppFramework.Core.Config.Model.Configuration;
using Platform.Contracts.Devices;

namespace AppFramework.Communication.Server;

/// <summary>
/// 网关运行期选项快照：从 <see cref="ServerConnectionSettings"/> 规整而来（URL 解析、时长夹取、凭据去空白），
/// 每轮连接尝试重新构建，令设置页热改动（心跳/重连间隔/端点/凭据）在下一次连上即生效。
/// </summary>
public sealed record ServerClientOptions
{
    /// <summary>连接开关。关闭时网关置 Disabled 且不发起任何网络请求。</summary>
    public required bool Enabled { get; init; }

    /// <summary>REST 基地址；配置非法时为 null（换令牌/兑换会失败并记日志）。</summary>
    public required Uri? BaseUri { get; init; }

    /// <summary>设备 Hub 地址；优先取配置 HubUrl，缺省由基地址拼 <see cref="DeviceHubPaths.Root"/>。</summary>
    public required Uri? HubUri { get; init; }

    /// <summary>心跳周期。</summary>
    public required TimeSpan Heartbeat { get; init; }

    /// <summary>重连退避初始延迟（指数上限见网关）。</summary>
    public required TimeSpan ReconnectBaseDelay { get; init; }

    /// <summary>应用键（M2M <c>X-App-Key</c>）。</summary>
    public required string AppKey { get; init; }

    /// <summary>应用 API Key（M2M <c>X-Api-Key</c>）。</summary>
    public required string ApiKey { get; init; }

    /// <summary>平台授权产品键；空 = 调用方回退到编译期产品身份。</summary>
    public required string ProductKey { get; init; }

    /// <summary>客户端运行时标识（检查更新/清单匹配与设备注册上报）。</summary>
    public required string RuntimeIdentifier { get; init; }

    /// <summary>无法探测运行时标识时的兜底值：与安装包自包含发布架构一致。</summary>
    public const string DefaultRuntimeIdentifier = "win-x64";

    /// <summary>
    /// 当前进程实际运行时标识（如 <c>win-x64</c>/<c>win-arm64</c>）：
    /// 更新清单匹配与设备注册一律以它为准，不再读取可编辑配置。
    /// </summary>
    public static string CurrentRuntimeIdentifier { get; } = ResolveCurrentRuntimeIdentifier();

    /// <summary>端点是否足以发起连接（基地址可解析）。</summary>
    public bool HasEndpoint => BaseUri is not null;

    /// <summary>设备接入凭据是否齐备；任缺一项网关保持 Disabled，绝不拿空凭据去试。</summary>
    public bool HasCredentials => AppKey.Length > 0 && ApiKey.Length > 0;

    public static ServerClientOptions From(ServerConnectionSettings s)
    {
        Uri? baseUri = TryAbs(s.BaseUrl);

        Uri? hubUri = TryAbs(ServerConnectionSettings.NormalizeHubUrl(s.HubUrl));
        if (hubUri is null && baseUri is not null)
        {
            hubUri = TryAbs(new Uri(baseUri, DeviceHubPaths.Root).ToString());
        }

        return new ServerClientOptions
        {
            Enabled = s.Enabled,
            BaseUri = baseUri,
            HubUri = hubUri,
            Heartbeat = TimeSpan.FromSeconds(Clamp(s.HeartbeatSeconds, 1, 3600)),
            ReconnectBaseDelay = TimeSpan.FromSeconds(Clamp(s.ReconnectSeconds, 1, 600)),
            AppKey = (s.AppKey ?? string.Empty).Trim(),
            ApiKey = (s.ApiKey ?? string.Empty).Trim(),
            ProductKey = (s.ProductKey ?? string.Empty).Trim(),
            RuntimeIdentifier = CurrentRuntimeIdentifier,
        };
    }

    /// <summary>规整运行时标识：空白回退当前进程实际 RID，其余去首尾空白。</summary>
    public static string NormalizeRuntimeIdentifier(string? runtimeIdentifier) =>
        string.IsNullOrWhiteSpace(runtimeIdentifier)
            ? CurrentRuntimeIdentifier
            : runtimeIdentifier.Trim();

    private static string ResolveCurrentRuntimeIdentifier()
    {
        string runtimeIdentifier = RuntimeInformation.RuntimeIdentifier;
        return string.IsNullOrWhiteSpace(runtimeIdentifier)
            ? DefaultRuntimeIdentifier
            : runtimeIdentifier.Trim();
    }

    private static Uri? TryAbs(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? u) && (u.Scheme == Uri.UriSchemeHttp || u.Scheme == Uri.UriSchemeHttps)
            ? u
            : null;

    private static int Clamp(int v, int min, int max) => v < min ? min : v > max ? max : v;
}
