using System.Text.Json;
using AppFramework.Communication.Upload.Models;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Communication.Upload.UploadRetry;

/// <summary>重发事件参数。</summary>
public sealed record UploadRetryEventArgs(
    string ChannelId,
    string SerialNumber,
    string? ModuleId,
    int Attempt,
    string? Error,
    bool Final);

/// <summary>
/// 上传失败缓存重发后台服务：按配置周期扫描到期记录并重放。
/// <para>
/// 成功即删；可重试失败则累加次数并推迟下次尝试；超过上限或被业务明确拒绝则转入死信目录，
/// 不再重发（避免对明确拒绝的报文无限重试）。
/// </para>
/// <para>
/// 与数据库入库的 Spool 是两条独立链路：Spool 只补入库，不补上传。
/// </para>
/// </summary>
public sealed class UploadRetryService
{
    private static readonly JsonSerializerOptions SerializerOptions = new() { PropertyNameCaseInsensitive = true };

    private readonly IUploadRetryStore _store;
    private readonly IUploadChannelCatalog _catalog;
    private readonly IConfigManager _config;
    private CancellationTokenSource? _cts;

    public UploadRetryService(IUploadRetryStore store, IUploadChannelCatalog catalog, IConfigManager config)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _catalog = catalog ?? throw new ArgumentNullException(nameof(catalog));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    /// <summary>重发成功（记录已删除）。</summary>
    public event EventHandler<UploadRetryEventArgs>? EntryRecovered;

    /// <summary>最终失败（已转入死信，不再重发）。</summary>
    public event EventHandler<UploadRetryEventArgs>? EntryFailed;

    public bool IsRunning => _cts is not null;

    public void Start()
    {
        if (_cts is not null)
        {
            return;
        }

        CancellationTokenSource cts = new();
        _cts = cts;
        _ = Task.Run(() => LoopAsync(cts.Token), cts.Token);
    }

    public void Stop()
    {
        CancellationTokenSource? cts = _cts;
        _cts = null;
        if (cts is null)
        {
            return;
        }

        cts.Cancel();
        cts.Dispose();
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            int intervalSeconds = 30;
            try
            {
                UploadRetrySettings settings = _config.Get<UploadRetrySettings>();
                intervalSeconds = Math.Clamp(settings.RetryIntervalSeconds, 5, 3600);
                if (settings.Enabled)
                {
                    await RunOnceAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"上传失败重发扫描异常：{ex.Message}", ex, "Upload", category: LogCategory.External);
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(intervalSeconds), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>扫描并重放一轮到期记录（供后台循环与测试调用）。</summary>
    public async Task RunOnceAsync(CancellationToken cancellationToken = default)
    {
        UploadRetrySettings settings = _config.Get<UploadRetrySettings>();
        IReadOnlyList<UploadRetryEntry> due = await _store.LoadDueAsync(DateTimeOffset.Now, cancellationToken)
            .ConfigureAwait(false);

        foreach (UploadRetryEntry entry in due)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!settings.ChannelIds.Contains(entry.ChannelId, StringComparer.OrdinalIgnoreCase))
            {
                // 已被移出白名单：保留记录但本轮不重发，避免误发。
                continue;
            }

            if (!_catalog.TryGet(entry.ChannelId, out IResultUploadChannel? channel)
                || channel is not IResultUploadChannelWithOutcome outcomeChannel)
            {
                await _store.MoveToDeadAsync(entry, cancellationToken).ConfigureAwait(false);
                Raise(EntryFailed, entry, "通道未注册或不支持结论上报", final: true);
                continue;
            }

            if (!channel.IsEnabled)
            {
                // 通道当前未启用：推迟到下一轮，不算失败次数。
                entry.NextAttemptAt = DateTimeOffset.Now.AddSeconds(Math.Clamp(settings.RetryIntervalSeconds, 5, 3600));
                await _store.SaveAsync(entry, cancellationToken).ConfigureAwait(false);
                continue;
            }

            TestResultUploadPayload? payload;
            try
            {
                payload = JsonSerializer.Deserialize<TestResultUploadPayload>(entry.PayloadJson, SerializerOptions);
            }
            catch (Exception ex)
            {
                await _store.MoveToDeadAsync(entry, cancellationToken).ConfigureAwait(false);
                Raise(EntryFailed, entry, $"载荷反序列化失败：{ex.Message}", final: true);
                continue;
            }

            if (payload is null)
            {
                await _store.MoveToDeadAsync(entry, cancellationToken).ConfigureAwait(false);
                Raise(EntryFailed, entry, "载荷为空", final: true);
                continue;
            }

            UploadAttemptOutcome outcome;
            try
            {
                outcome = await outcomeChannel.TryUploadAsync(payload, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                outcome = UploadAttemptOutcome.Retry(ex.Message, ex);
            }

            if (outcome.IsSuccess)
            {
                await _store.DeleteAsync(entry, cancellationToken).ConfigureAwait(false);
                AppLogger.Info($"[{entry.ChannelId}] 缓存重发成功：SN={payload.SerialNumber}（第 {entry.Attempt + 1} 次）",
                    "Upload", category: LogCategory.External);
                Raise(EntryRecovered, entry, null, final: false);
                continue;
            }

            entry.Attempt++;
            entry.LastError = outcome.Message ?? outcome.Error?.Message;
            if (outcome.Status == UploadAttemptStatus.Rejected || entry.Attempt >= settings.MaxAttempts)
            {
                await _store.MoveToDeadAsync(entry, cancellationToken).ConfigureAwait(false);
                AppLogger.Error(
                    $"[{entry.ChannelId}] 缓存重发终止（尝试 {entry.Attempt} 次）：SN={payload.SerialNumber}，原因 {entry.LastError}",
                    outcome.Error, "Upload", category: LogCategory.External);
                Raise(EntryFailed, entry, entry.LastError, final: true);
                continue;
            }

            entry.NextAttemptAt = DateTimeOffset.Now.AddSeconds(Math.Clamp(settings.RetryIntervalSeconds, 5, 3600));
            await _store.SaveAsync(entry, cancellationToken).ConfigureAwait(false);
            AppLogger.Warn($"[{entry.ChannelId}] 缓存重发失败（第 {entry.Attempt} 次）：SN={payload.SerialNumber}，原因 {entry.LastError}",
                "Upload", category: LogCategory.External);
        }
    }

    private void Raise(EventHandler<UploadRetryEventArgs>? handler, UploadRetryEntry entry, string? error, bool final)
    {
        if (handler is null)
        {
            return;
        }

        try
        {
            string serial = TryReadSerial(entry.PayloadJson);
            handler(this, new UploadRetryEventArgs(entry.ChannelId, serial, TryReadModuleId(entry.PayloadJson), entry.Attempt, error, final));
        }
        catch (Exception ex)
        {
            AppLogger.Error($"上传重发事件回调异常：{ex.Message}", ex, "Upload", category: LogCategory.External);
        }
    }

    private static string TryReadSerial(string payloadJson)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payloadJson);
            return document.RootElement.TryGetProperty("SerialNumber", out JsonElement value) ? value.GetString() ?? string.Empty : string.Empty;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    private static string? TryReadModuleId(string payloadJson)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(payloadJson);
            return document.RootElement.TryGetProperty("ModuleId", out JsonElement value) ? value.GetString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
