using AppFramework.Communication.Server;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Server.Shared.Contracts;
using AppFramework.UI.Notifications;

namespace AppFramework.Services.Updates;

/// <summary>
/// 版本发布推送接收服务（W3 事件推送）：收到设备 Hub 应用组的 <c>ReleasePublished</c> 广播后，
/// 抖动回拉一次版本 check——推送只是提示，是否有更新一律以 <see cref="UpdateClient.CheckUpdateAsync"/> 结果为准。
/// <para>
/// 与授权监控同构：组合根 <c>Start()</c> 一次、退出随 DI 容器 <c>Dispose</c>；
/// 连续发布用最新优先去抖折成一次检查，检查失败只记日志，不影响设置页手动检查。
/// </para>
/// </summary>
public sealed class ReleasePushService : IDisposable
{
    private const string Source = "ReleasePush";

    private readonly IServerGateway _gateway;
    private readonly UpdateClient _updates;

    /// <summary>推送去抖的换代锁：新的一次发布取消上一轮未到期的抖动等待。</summary>
    private readonly object _pushGate = new();

    private CancellationTokenSource? _pushDebounce;
    private bool _started;
    private bool _disposed;

    public ReleasePushService(IServerGateway gateway, UpdateClient updates)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _updates = updates ?? throw new ArgumentNullException(nameof(updates));
    }

    /// <summary>开始订阅发布推送（幂等；未连接时不会有推送，也不产生流量）。</summary>
    public void Start()
    {
        if (_started || _disposed)
        {
            return;
        }
        _started = true;
        _gateway.ReleasePublishedReceived += OnReleasePublished;
    }

    private void OnReleasePublished(ReleasePublishedCommand command)
    {
        CancellationToken token;
        lock (_pushGate)
        {
            _pushDebounce?.Cancel();
            _pushDebounce?.Dispose();
            _pushDebounce = new CancellationTokenSource();
            token = _pushDebounce.Token;
        }

        _ = CheckAfterPushAsync(token);
    }

    private async Task CheckAfterPushAsync(CancellationToken token)
    {
        try
        {
            // 0–5s 均匀随机抖动（设计 §6.5）：应用组广播同刻到达全部在线实例，
            // 不抖动会把回拉变成对版本 check 接口的并发洪峰，撞限流后反而丢失更新提示。
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(5001)), token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // 更近的发布取代了本轮，或进程退出中
            return;
        }

        try
        {
            UpdateCheckOutcome outcome = await _updates.CheckUpdateAsync(token).ConfigureAwait(false);
            if (outcome.HasUpdate && outcome.Response is { } response)
            {
                string text = string.Format(LanguageManager.Instance["PUSH_Msg_NewVersion"], response.LatestVersion);
                PostToUi(() => NotificationManager.Success(text));
            }
        }
        catch (OperationCanceledException)
        {
            // 退出中
        }
        catch (Exception exception)
        {
            AppLogger.Warn(
                $"发布推送后更新检查失败（不影响设置页手动检查）：{exception.Message}",
                Source,
                category: LogCategory.External);
        }
    }

    /// <summary>提示宿主在 UI 线程上，后台回调统一编组过去。</summary>
    private static void PostToUi(Action action)
    {
        if (System.Windows.Application.Current?.Dispatcher is { } dispatcher)
        {
            dispatcher.BeginInvoke(action);
        }
        else
        {
            action();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        try
        {
            _gateway.ReleasePublishedReceived -= OnReleasePublished;
        }
        catch (Exception exception)
        {
            AppLogger.Warn("发布推送服务解绑网关订阅失败：" + exception.Message, Source, category: LogCategory.External);
        }

        lock (_pushGate)
        {
            _pushDebounce?.Cancel();
            _pushDebounce?.Dispose();
            _pushDebounce = null;
        }
    }
}
