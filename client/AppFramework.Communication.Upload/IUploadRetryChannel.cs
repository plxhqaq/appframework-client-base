namespace AppFramework.Communication.Upload;

/// <summary>
/// 通道接入失败缓存重发的开关与缓存文件夹。
/// <para>
/// 两项都来自接口自己的设置（如 MesApi.json / DataSendApi.json），框架不再提供全局开关；
/// <see cref="CacheDirectory"/> 是重发根目录下的文件夹名，留空时使用 default。
/// </para>
/// </summary>
public sealed record UploadRetryPolicy(bool Enabled, string CacheDirectory);

/// <summary>
/// 声明本通道接入框架的失败缓存重发。
/// <para>
/// 框架只提供引擎（结论判定、落盘、周期重发、死信、最终失败告警）；
/// 是否接入、缓存到哪个文件夹由接口自身设置决定。未实现本接口的通道行为保持不变。
/// </para>
/// </summary>
public interface IUploadRetryChannel : IResultUploadChannelWithOutcome
{
    /// <summary>当前接入配置；<see cref="UploadRetryPolicy.Enabled"/> 为 false 时失败只记日志。</summary>
    UploadRetryPolicy RetryPolicy { get; }
}
