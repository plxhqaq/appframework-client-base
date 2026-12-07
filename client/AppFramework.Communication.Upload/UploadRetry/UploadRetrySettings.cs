using AppFramework.Core.Config;
using AppFramework.Core.Config.Interface;
using AppFramework.Core.Config.Model;

namespace AppFramework.Communication.Upload.UploadRetry;

/// <summary>
/// 上传失败缓存重发配置（独立保存 UploadRetry.json，热更新生效）。
/// <para>
/// 这是<b>框架级</b>能力：任何实现 <see cref="IResultUploadChannelWithOutcome"/> 的通道
/// 都可以按 <see cref="ChannelIds"/> 纳入，与具体接口无关。
/// </para>
/// </summary>
[ConfigFile("UploadRetry")]
public sealed class UploadRetrySettings : IConfigItem
{
    public int Version { get; set; } = 1;

    /// <summary>总开关；关闭时上传失败只记日志，不落盘不重发。</summary>
    public bool Enabled { get; set; }

    /// <summary>重发扫描周期（秒）。</summary>
    [ConfigRange(5, 3600, DecimalPlaces = 0, Increment = 5)]
    public int RetryIntervalSeconds { get; set; } = 30;

    /// <summary>单条最大尝试次数；超过后转入死信目录，不再重发。</summary>
    [ConfigRange(1, 100, DecimalPlaces = 0, Increment = 1)]
    public int MaxAttempts { get; set; } = 10;

    /// <summary>纳入缓存重发的通道标识集合（空集合 = 不纳入任何通道）。</summary>
    public List<string> ChannelIds { get; set; } = [];

    /// <summary>是否在最终失败（转入死信）时抛出告警。</summary>
    public bool NotifyOnFinalFailure { get; set; } = true;

    public void ResetToDefault() => ConfigDefaults.CopyFromFresh(this);
}
