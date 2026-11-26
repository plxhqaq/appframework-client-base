namespace AppFramework.Communication.Server;

/// <summary>
/// 依赖服务端能力的客户端功能项（ST-11 离线门禁）。离线（含禁用/连接中）时对应功能自动隐藏/禁用。
/// </summary>
public enum ServerFeature
{
    /// <summary>单次密钥登录入口（S8/C3）。</summary>
    SingleLoginKey,

    /// <summary>服务端账号登录（S7）。</summary>
    ServerLogin,

    /// <summary>检查更新（S11）。</summary>
    CheckUpdate,

    /// <summary>配置/档案备份推送（S6）。</summary>
    BackupPush,

    /// <summary>在线使用文档（S9）。</summary>
    OnlineDocs,

    /// <summary>安装包下载（S12）。</summary>
    InstallerDownload,
}
