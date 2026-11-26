using AppFramework.Server.Shared.Enums;

namespace AppFramework.Server.Shared.Hubs;

/// <summary>下发配置/档案指令（服务端→客户端，仅待机时下发）。</summary>
public sealed record ConfigPushCommand(
    Guid BackupId,
    BackupPayloadKind Kind,
    /// <summary>归档内容（JSON 文本）；小载荷直传，大载荷为 null（改走 <see cref="DownloadUrl"/>）。</summary>
    string? PayloadJson,
    /// <summary>大载荷（&gt;64KB）时的 REST 下载地址，由客户端自行拉取。</summary>
    string? DownloadUrl,
    /// <summary>载荷内容 SHA256（十六进制小写），供客户端完整性校验。</summary>
    string? Sha256,
    /// <summary>是否在客户端应用成功后触发重启。</summary>
    bool RestartAfterApply,
    /// <summary>备份所属分支（已归一，空值 = "default"）：客户端据此拒绝跨分支下发。</summary>
    string? Branch = null);

/// <summary>客户端应用下发后的回执。</summary>
public sealed record ConfigPushAck(Guid BackupId, bool Success, string? Message);

/// <summary>重启指令（下发后可选）。</summary>
public sealed record RestartCommand(string? Reason);
