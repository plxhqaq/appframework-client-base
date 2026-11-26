namespace AppFramework.Server.Shared.Enums;

/// <summary>设备在线状态（服务端记录，供设备概览卡片展示）。</summary>
public enum DeviceOnlineStatus
{
    /// <summary>离线（超过心跳超时未上报）。</summary>
    Offline = 0,

    /// <summary>在线。</summary>
    Online = 1,

    /// <summary>在线且处于待机（非运行）状态——仅此时允许配置/档案下发。</summary>
    Idle = 2,
}

/// <summary>文档分类。客户端仅能获取 <see cref="ClientUsage"/> 类。</summary>
public enum DocumentCategory
{
    /// <summary>客户端使用文档。</summary>
    ClientUsage = 0,

    /// <summary>服务端前端使用文档。</summary>
    ServerWebUsage = 1,

    /// <summary>API 文档。</summary>
    ApiDoc = 2,

    /// <summary>其它文档。</summary>
    Other = 3,
}

/// <summary>配置/档案备份的数据种类。</summary>
public enum BackupPayloadKind
{
    /// <summary>客户端配置文件（ConfigManager 的各 [ConfigFile] json）。</summary>
    Config = 0,

    /// <summary>测试档案（ProfileManager 的 JSON 档案）。</summary>
    Profile = 1,
}
