using AppFramework.Communication.Upload.Models;

namespace AppFramework.Communication.Upload;

/// <summary>上传尝试结论分类。</summary>
public enum UploadAttemptStatus
{
    /// <summary>已成功送达。</summary>
    Success,

    /// <summary>未送达且值得重试（网络不通、超时、5xx 等）。</summary>
    Retryable,

    /// <summary>未送达但不重试（未启用、参数非法、业务明确拒绝等）。</summary>
    Rejected
}

/// <summary>单次上传尝试的结论。</summary>
public sealed record UploadAttemptOutcome(UploadAttemptStatus Status, string? Message = null, Exception? Error = null)
{
    public bool IsSuccess => Status == UploadAttemptStatus.Success;

    public static UploadAttemptOutcome Ok() => new(UploadAttemptStatus.Success);

    public static UploadAttemptOutcome Retry(string? message, Exception? error = null) =>
        new(UploadAttemptStatus.Retryable, message, error);

    public static UploadAttemptOutcome Reject(string? message) => new(UploadAttemptStatus.Rejected, message);
}

/// <summary>
/// 可表达失败结论的上传通道。
/// <para>
/// 既有 <see cref="IResultUploadChannel.UploadAsync"/> 的契约是「不抛异常、失败只记日志」，
/// 调度器因此看不到失败，也无法判断该不该重试。实现本接口的通道额外提供带结论的入口，
/// 供调度器记录失败日志并按需写入失败缓存重发队列；未实现的通道行为保持不变。
/// </para>
/// </summary>
public interface IResultUploadChannelWithOutcome : IResultUploadChannel
{
    /// <summary>执行上传并返回结论；实现内部仍不得向调用方抛异常。</summary>
    Task<UploadAttemptOutcome> TryUploadAsync(
        TestResultUploadPayload payload,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 带结论通道的单次分发结果（供调用方把通道结论同步到工位日志等展示层，
/// 不改变 <see cref="ResultUploadDispatcher"/> 的日志与重试行为）。
/// </summary>
/// <param name="ChannelId">通道标识</param>
/// <param name="Status">本次上传尝试结论</param>
/// <param name="Message">失败原因（成功时为 null）</param>
/// <param name="RetryQueued">失败且已写入重发队列时为 true</param>
public sealed record UploadChannelDispatchResult(
    string ChannelId,
    UploadAttemptStatus Status,
    string? Message,
    bool RetryQueued);
