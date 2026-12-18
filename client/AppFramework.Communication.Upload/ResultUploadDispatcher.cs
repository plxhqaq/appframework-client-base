using System.Collections.Concurrent;
using System.Text.Json;
using AppFramework.Communication.Upload.Models;
using AppFramework.Communication.Upload.UploadRetry;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Upload;

/// <summary>
/// 结果上传调度器：测试完成后遍历所有已注册通道，对启用的通道执行上传。
/// 设计原则：绝不阻塞测试流程——单通道失败只记日志，不影响其他通道。
/// 需求2：调度前按模块上传编排取本通道视图（无编排/无该通道视图时即全量载荷）。
/// <para>
/// 对实现 <see cref="IResultUploadChannelWithOutcome"/> 的通道，调度器能看到失败结论：
/// 一律记失败日志；结论为可重试且该通道实现了 <see cref="IUploadRetryChannel"/> 并打开
/// <see cref="IUploadRetryChannel.RetryPolicy"/> 开关时，把载荷写入失败缓存重发队列。
/// 未接入缓存重发的通道行为保持不变。
/// </para>
/// </summary>
public sealed class ResultUploadDispatcher
{
    private static readonly JsonSerializerOptions SerializerOptions = new();

    private readonly IEnumerable<IResultUploadChannel> _channels;
    private readonly Core.Config.Service.IConfigManager _config;
    private readonly IUploadRetryStore? _retryStore;
    private readonly ConcurrentDictionary<string, DateTimeOffset> _enqueuedKeys = new(StringComparer.Ordinal);

    public ResultUploadDispatcher(
        IEnumerable<IResultUploadChannel> channels,
        Core.Config.Service.IConfigManager config,
        IUploadRetryStore? retryStore = null)
    {
        _channels = channels;
        _config = config;
        _retryStore = retryStore;
    }

    /// <summary>
    /// 向所有启用的通道分发上传载荷。整体异常隔离，绝不向调用方抛异常。
    /// </summary>
    public Task DispatchAsync(TestResultUploadPayload payload, CancellationToken cancellationToken = default)
        => DispatchCoreAsync(payload, onChannelDispatched: null, cancellationToken);

    /// <summary>
    /// 向所有启用的通道分发上传载荷，并在每个带结论通道执行完后回调其结论。
    /// 回调异常被隔离，不影响上传与其他通道；整体异常隔离，绝不向调用方抛异常。
    /// </summary>
    public Task DispatchAsync(
        TestResultUploadPayload payload,
        Action<UploadChannelDispatchResult> onChannelDispatched,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(onChannelDispatched);
        return DispatchCoreAsync(payload, onChannelDispatched, cancellationToken);
    }

    private async Task DispatchCoreAsync(
        TestResultUploadPayload payload,
        Action<UploadChannelDispatchResult>? onChannelDispatched,
        CancellationToken cancellationToken)
    {
        // 总开关检查
        if (!_config.Get<Core.Config.Model.Configuration.SoftwareSettings>().EnableResultUpload)
        {
            return;
        }

        int attempted = 0;
        int failed = 0;
        List<string> failedChannels = [];

        foreach (IResultUploadChannel channel in _channels)
        {
            if (!channel.IsEnabled || payload.IsChannelExcluded(channel.ChannelId) || !payload.IsChannelAllowed(channel.ChannelId))
            {
                continue;
            }

            attempted++;
            // 模块编排已按通道预投影；无视图时 ForChannel 原样返回全量载荷（改造前行为）
            TestResultUploadPayload view = payload.ForChannel(channel.ChannelId);

            if (channel is IResultUploadChannelWithOutcome outcomeChannel)
            {
                UploadAttemptOutcome outcome;
                try
                {
                    outcome = await outcomeChannel.TryUploadAsync(view, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    outcome = UploadAttemptOutcome.Retry(ex.Message, ex);
                }

                if (outcome.IsSuccess)
                {
                    NotifyChannelDispatched(
                        onChannelDispatched,
                        new UploadChannelDispatchResult(channel.ChannelId, outcome.Status, null, RetryQueued: false));
                    continue;
                }

                failed++;
                failedChannels.Add(channel.ChannelId);
                AppLogger.Warn(
                    $"[{channel.ChannelId}] 上传失败：SN={payload.SerialNumber}，{outcome.Message ?? outcome.Error?.Message}",
                    "Upload", category: LogCategory.External);
                bool retryQueued = false;
                if (outcome.Status == UploadAttemptStatus.Retryable)
                {
                    retryQueued = await TryEnqueueRetryAsync(channel, view, outcome, cancellationToken).ConfigureAwait(false);
                }

                NotifyChannelDispatched(
                    onChannelDispatched,
                    new UploadChannelDispatchResult(
                        channel.ChannelId,
                        outcome.Status,
                        outcome.Message ?? outcome.Error?.Message,
                        retryQueued));
                continue;
            }

            try
            {
                await channel.UploadAsync(view, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failed++;
                failedChannels.Add(channel.ChannelId);
                AppLogger.Error($"[{channel.ChannelId}] 上传异常：{ex.Message}", ex, "Upload", category: LogCategory.External);
            }
        }

        // 一次测试只落一条汇总（各通道细节由通道自己或传输层记录），避免逐通道刷屏
        if (attempted == 0)
        {
            return;
        }

        if (failed == 0)
        {
            AppLogger.Info($"结果上传完成：SN={payload.SerialNumber}，{attempted} 个通道均无异常", "Upload", category: LogCategory.External);
        }
        else
        {
            AppLogger.Warn(
                $"结果上传完成：SN={payload.SerialNumber}，{attempted} 个通道，失败 {failed} 个（{string.Join("、", failedChannels)}）",
                "Upload",
                category: LogCategory.External);
        }
    }

    /// <summary>把可重试的失败载荷写入重发队列（按接口自身开关；同一结果只入队一次）。</summary>
    /// <returns>是否确实写入了重发队列。</returns>
    private async Task<bool> TryEnqueueRetryAsync(
        IResultUploadChannel channel,
        TestResultUploadPayload payload,
        UploadAttemptOutcome outcome,
        CancellationToken cancellationToken)
    {
        if (_retryStore is null || channel is not IUploadRetryChannel retryChannel)
        {
            return false;
        }

        UploadRetryPolicy policy = retryChannel.RetryPolicy;
        if (!policy.Enabled)
        {
            return false;
        }

        string channelId = channel.ChannelId;
        string key = $"{channelId}|{payload.ModuleId}|{payload.SerialNumber}|{payload.FinishedAt:O}";
        if (!_enqueuedKeys.TryAdd(key, DateTimeOffset.Now))
        {
            return false;
        }

        PruneEnqueuedKeys();

        UploadRetryEntry entry = new()
        {
            ChannelId = channelId,
            IdempotencyKey = key,
            CreatedAt = DateTimeOffset.Now,
            NextAttemptAt = DateTimeOffset.Now.AddSeconds(UploadRetryService.RetryIntervalSeconds),
            Attempt = 0,
            LastError = outcome.Message ?? outcome.Error?.Message,
            PayloadJson = JsonSerializer.Serialize(payload, SerializerOptions),
            CacheDirectory = policy.CacheDirectory
        };

        try
        {
            await _retryStore.SaveAsync(entry, cancellationToken).ConfigureAwait(false);
            AppLogger.Info($"[{channelId}] 已写入上传失败重发队列：SN={payload.SerialNumber}", "Upload", category: LogCategory.External);
            return true;
        }
        catch (Exception ex)
        {
            AppLogger.Error($"[{channelId}] 写入上传失败重发队列失败：{ex.Message}", ex, "Upload", category: LogCategory.External);
            return false;
        }
    }

    private static void NotifyChannelDispatched(
        Action<UploadChannelDispatchResult>? callback,
        UploadChannelDispatchResult result)
    {
        if (callback is null)
        {
            return;
        }

        try
        {
            callback(result);
        }
        catch (Exception ex)
        {
            AppLogger.Warn($"上传结果回调处理异常（{result.ChannelId}）：{ex.Message}", "Upload", category: LogCategory.External);
        }
    }

    /// <summary>幂等键集合只用于防重复入队，保留一天即可，避免无限增长。</summary>
    private void PruneEnqueuedKeys()
    {
        if (_enqueuedKeys.Count <= 2000)
        {
            return;
        }

        DateTimeOffset cutoff = DateTimeOffset.Now.AddDays(-1);
        foreach (KeyValuePair<string, DateTimeOffset> pair in _enqueuedKeys)
        {
            if (pair.Value < cutoff)
            {
                _enqueuedKeys.TryRemove(pair.Key, out _);
            }
        }
    }
}
