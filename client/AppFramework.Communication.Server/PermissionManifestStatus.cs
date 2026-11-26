namespace AppFramework.Communication.Server;

/// <summary>
/// 应用权限清单在本进程内的只读状态（M2.1）。仅供设置页展示，不提供锁定/解锁操作——
/// 锁定/解锁只在平台管理台执行。
/// </summary>
public enum PermissionManifestStatus
{
    /// <summary>尚未换到 M2M 令牌，或未启用/未配置。</summary>
    Unknown = 0,

    /// <summary>平台报告未锁定，正在或等待本次连接上报。</summary>
    Pending = 1,

    /// <summary>平台报告/上报结果已锁定，本进程不再上报。</summary>
    Locked = 2,

    /// <summary>平台报告未锁定，但本进程未执行上报（未注入上报客户端）。</summary>
    Unlocked = 3,

    /// <summary>上报失败（见错误码）；是否重试取决于失败分类。</summary>
    UploadFailed = 4,
}
