namespace AppFramework.Server.Shared.Enums;

/// <summary>
/// 客户端与服务端之间的连接状态（供状态指示灯与离线门禁使用）。
/// 客户端 <c>IServerGateway.ConnectionState</c> 与服务端无关，纯客户端侧观测；
/// 枚举值同时用于服务端设备在线状态回显。
/// </summary>
public enum ServerConnectionState
{
    /// <summary>未启用服务器连接（配置开关关闭）。</summary>
    Disabled = 0,

    /// <summary>已配置但未连接。</summary>
    Offline = 1,

    /// <summary>正在连接 / 重连中。</summary>
    Connecting = 2,

    /// <summary>已连接且鉴权通过。</summary>
    Online = 3,
}
