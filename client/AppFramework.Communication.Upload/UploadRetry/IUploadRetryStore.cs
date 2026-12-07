using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppFramework.Communication.Upload.UploadRetry;

/// <summary>一条待重发的上传记录。</summary>
public sealed class UploadRetryEntry
{
    /// <summary>通道标识。</summary>
    public string ChannelId { get; set; } = string.Empty;

    /// <summary>幂等键：同一通道+模块+条码+完成时间只入队一次。</summary>
    public string IdempotencyKey { get; set; } = string.Empty;

    /// <summary>首次入队时间。</summary>
    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>下次尝试时间。</summary>
    public DateTimeOffset NextAttemptAt { get; set; }

    /// <summary>已尝试次数（首次入队为 0）。</summary>
    public int Attempt { get; set; }

    /// <summary>最近一次失败原因。</summary>
    public string? LastError { get; set; }

    /// <summary>上传载荷 JSON（<see cref="Models.TestResultUploadPayload"/> 的序列化结果）。</summary>
    public string PayloadJson { get; set; } = string.Empty;

    /// <summary>落盘文件路径（运行时回填，不参与序列化）。</summary>
    [JsonIgnore]
    public string? FilePath { get; set; }
}

/// <summary>上传失败缓存重发的持久化存储。</summary>
public interface IUploadRetryStore
{
    /// <summary>新增或更新一条记录（幂等键相同则覆盖）。</summary>
    Task SaveAsync(UploadRetryEntry entry, CancellationToken cancellationToken = default);

    /// <summary>取已到期的记录（按入队时间升序）。</summary>
    Task<IReadOnlyList<UploadRetryEntry>> LoadDueAsync(DateTimeOffset now, CancellationToken cancellationToken = default);

    /// <summary>删除一条记录（重发成功）。</summary>
    Task DeleteAsync(UploadRetryEntry entry, CancellationToken cancellationToken = default);

    /// <summary>转入死信目录（超过最大尝试次数或被业务明确拒绝）。</summary>
    Task MoveToDeadAsync(UploadRetryEntry entry, CancellationToken cancellationToken = default);

    /// <summary>当前待重发条数。</summary>
    Task<int> CountAsync(CancellationToken cancellationToken = default);
}
