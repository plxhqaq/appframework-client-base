namespace AppFramework.Server.Shared.Contracts;

/// <summary>
/// 授权事实态（服务端只下发事实，宽限换算由客户端完成）。
/// <para>
/// <see cref="Unmanaged"/> 是升级平滑的关键：平台未启用授权管理时返回该状态，客户端不限制。
/// </para>
/// </summary>
public enum LicenseStatusKind
{
    /// <summary>授权有效（含试用）。</summary>
    Active = 0,

    /// <summary>已过期（客户端据此进入宽限或锁定）。</summary>
    Expired = 1,

    /// <summary>已吊销（管理端意志，客户端直接锁定）。</summary>
    Revoked = 2,

    /// <summary>已暂停（管理端意志，客户端直接锁定）。</summary>
    Suspended = 3,

    /// <summary>服务端没有该设备的授权记录，且自动试用已关闭/用尽。</summary>
    Unlicensed = 4,

    /// <summary>本部署未启用授权管理。客户端不限制。</summary>
    Unmanaged = 5,
}

/// <summary>授权类型：试用 / 正式。</summary>
public enum LicenseKind
{
    /// <summary>试用。</summary>
    Trial = 0,

    /// <summary>正式授权。</summary>
    Official = 1,
}

/// <summary>授权变更类型（推送用，仅作提示文案分流，客户端不据此算到期日）。</summary>
public enum LicenseChangeAction
{
    /// <summary>发放/续期（含参数变更）。</summary>
    Changed = 0,

    /// <summary>吊销。</summary>
    Revoked = 1,

    /// <summary>恢复。</summary>
    Restored = 2,

    /// <summary>删除记录（视作未授权）。</summary>
    Deleted = 3,
}

/// <summary>
/// 授权变更实时下发指令（平台设备 Hub 映射到旧门面）。
/// <para>载荷里的日期/编号仅供客户端提示文案使用，不作为判定依据：客户端收到后一律重新拉取并验签在线快照。</para>
/// </summary>
public sealed record LicenseChangedCommand(
    Guid DeviceId,
    LicenseStatusKind Status,
    LicenseKind Kind,
    DateTimeOffset? NotBefore,
    DateTimeOffset? NotAfter,
    string? LicenseNo,
    LicenseChangeAction Action);
