using AppFramework.Core.Config.Interface;
using AppFramework.Core.Utils;

namespace AppFramework.Core.Config.Model.Configuration
{
    /// <summary>
    /// 服务器连接设置（ST-11）：客户端到服务端平台（HTTP + SignalR）的连接开关与端点。
    /// <para>
    /// 默认端点为新平台设备通路：明文 HTTP 的 <c>/api</c> 与 <c>/hubs/devices</c>
    /// （平台通用设备 Hub；新平台原生客户端走 <c>/hubs/platform</c>，老端经客户端适配器接入通用设备 Hub）。
    /// 设备端没有自签证书信任链，默认**不走 8444 https**；公网部署必须先换受信证书或反代 TLS。
    /// </para>
    /// <para>
    /// 设备接入凭据改用应用 API Key（M2M）：<see cref="AppKey"/>/<see cref="ApiKey"/> 由管理台为
    /// 「设备接入」应用签发，网关用它换服务端 JWT，独立于用户对本地/服务端账号的登录交互。
    /// 默认**不内置任何凭据**，任一为空时网关保持 <c>Disabled</c> 并提示配置，不会拿空凭据去试。
    /// </para>
    /// <para>
    /// <see cref="UserName"/>/<see cref="Password"/> 仅为老配置文件保留（迁移前的设备账号登录），
    /// 网关不再使用；M8 设置页收口后删除。
    /// </para>
    /// 与本地数据库连接（<see cref="ConnectionSettings"/>）、上传类配置（MesApi/IoTApi/MqttApi）相互独立。
    /// </summary>
    [ConfigFile("ServerConnection")]
    public class ServerConnectionSettings : IConfigItem
    {
        /// <summary>配置结构版本号</summary>
        public int Version { get; set; } = 1;

        /// <summary>是否启用服务器连接。关闭后网关置 <c>Disabled</c>，离线门禁随之生效。</summary>
        public bool Enabled { get; set; } = false;

        /// <summary>
        /// 服务端基地址（REST）。默认新平台设备通路：明文 HTTP 的 <c>/api</c>
        /// （平台 SDK 自行追加 <c>/api/v1</c>）。也可改用 API 直连端口（如 <c>18888</c>），按现场实际端口填写。
        /// </summary>
        public string BaseUrl { get; set; } = "http://10.1.17.221";

        /// <summary>
        /// SignalR 通用设备 Hub 完整地址。平台设备域提供 <c>/hubs/devices</c>（设备注册/心跳/工位/下发/重启），
        /// 老端通过客户端适配器接入；新平台原生客户端继续走 <c>/hubs/platform</c>。设备端走明文 HTTP。
        /// </summary>
        public string HubUrl { get; set; } = "http://10.1.17.221/hubs/devices";

        /// <summary>
        /// 老配置里的单设备 Hub 路径 <c>/hubs/device</c> 在新平台不存在（平台只有通用设备 Hub
        /// <c>/hubs/devices</c>）。加载/连接时自动改写，避免历史配置带着旧路径导致 404。
        /// </summary>
        public static string NormalizeHubUrl(string? hubUrl)
        {
            if (string.IsNullOrWhiteSpace(hubUrl))
            {
                return string.Empty;
            }

            string trimmed = hubUrl.Trim();
            if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri)
                && string.Equals(uri.AbsolutePath.TrimEnd('/'), "/hubs/device", StringComparison.OrdinalIgnoreCase))
            {
                var builder = new UriBuilder(uri)
                {
                    Path = "/hubs/devices",
                    Query = string.Empty,
                    Fragment = string.Empty,
                };
                return builder.Uri.ToString().TrimEnd('/');
            }

            return trimmed;
        }

        /// <summary>心跳周期（秒）。</summary>
        [ConfigRange(5, 30)]
        public int HeartbeatSeconds { get; set; } = 10;

        /// <summary>断线重连的初始退避（秒），指数退避上限见网关实现。</summary>
        [ConfigRange(1, 600)]
        public int ReconnectSeconds { get; set; } = 5;

        /// <summary>
        /// 应用键（平台 M2M 请求头 <c>X-App-Key</c>）：管理台「应用」页为设备接入创建的应用标识。
        /// 与 <see cref="ApiKey"/> 任一为空时网关保持 <c>Disabled</c>。
        /// </summary>
        public string AppKey { get; set; } = string.Empty;

        /// <summary>
        /// 应用 API Key（平台 M2M 请求头 <c>X-Api-Key</c>）：管理台按应用签发，仅存本机配置；
        /// 泄露等同于该应用被授予的权限（版本/文档/备份/授权只读等），只能吊销重发。
        /// </summary>
        public string ApiKey { get; set; } = string.Empty;

        /// <summary>
        /// 平台授权产品键（<c>full</c>/<c>full-lic</c> …）：在线授权状态查询与离线码校验的产品维度。
        /// 留空 = 使用编译期产品身份 <see cref="AppBranchIdentity.Current"/>（安装包内嵌，最权威）。
        /// 仅供现场按站点覆盖；填错会导致授权状态按错误产品查询。
        /// </summary>
        public string ProductKey { get; set; } = string.Empty;

        /// <summary>
        /// 客户端运行时标识（.NET RID，如 <c>win-x64</c>/<c>win-arm64</c>）：检查更新与清单下载的匹配维度，
        /// 也作为平台设备注册的运行时上报。运行期始终以当前进程的 RID 为准，本字段仅为老配置无损读写保留。
        /// </summary>
        public string RuntimeIdentifier { get; set; } = "win-x64";

        /// <summary>老版设备级登录账号（已停用，仅保留字段以便老配置 JSON 无损读写）。</summary>
        public string UserName { get; set; } = string.Empty;

        /// <summary>老版设备级登录口令（已停用，仅保留字段以便老配置 JSON 无损读写）。</summary>
        public string Password { get; set; } = string.Empty;

        /// <summary>
        /// 自定义设备名称（可空）。随设备注册上报为节点自定义名（管理端改过名后以管理端为准）；
        /// 本机展示与备份文件命名仍用「自定义名-机器名」。
        /// 留空则只用机器名；修改后保存并重连生效。
        /// </summary>
        public string DeviceDisplayName { get; set; } = string.Empty;

        public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);

        public IEnumerable<string> Validate()
        {
            if (Enabled && string.IsNullOrWhiteSpace(BaseUrl))
                yield return "启用服务器连接时 BaseUrl 不能为空";

            if (DeviceDisplayName is { Length: > 0 } && DeviceDisplayName.Trim().Length > 32)
                yield return "自定义设备名称过长（建议不超过 32 字符）";

            if (DeviceDisplayName?.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                yield return "自定义设备名称不能包含文件名字符（\\ / : * ? \" < > |）——它会参与备份文件命名";

            string productKey = (ProductKey ?? string.Empty).Trim();
            if (productKey.Length > 0 && !IsSafeToken(productKey, allowDot: false))
                yield return "产品键只能包含字母、数字、连字符与下划线（如 full-lic）";
        }

        private static bool IsSafeToken(string value, bool allowDot)
        {
            if (value.Length > 64)
                return false;

            foreach (char c in value)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_' || (allowDot && c == '.')))
                    return false;
            }

            return true;
        }
    }
}
