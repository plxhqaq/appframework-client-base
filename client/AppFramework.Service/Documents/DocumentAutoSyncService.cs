using AppFramework.Communication.Server;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;

namespace AppFramework.Service.Documents;

/// <summary>
/// 文档自动增量同步触发器（ST-14 §4：复用 ST-11/ST-12/ST-13 的连接时机）。
/// <para>
/// 只做一件事：观察网关状态，每次转入 <see cref="ServerConnectionState.Online"/> 就在后台跑一次
/// <see cref="DocumentSyncService.SyncAsync"/>。增量判定与原子落盘都在同步层，这里不碰文件；
/// 离线/连接中一律不动本地副本，内置种子照常可读。
/// </para>
/// 与备份协调器同构：组合根 <c>Start()</c> 一次，退出随 DI 容器 <c>Dispose</c>；
/// 重连会再触发一次同步（hash 相同即跳过，代价只是一次清单查询），期间用 <c>_running</c> 防重入。
/// </summary>
public sealed class DocumentAutoSyncService : IDisposable
{
    private const string Source = "DocumentAutoSync";

    private readonly DocumentSyncService _sync;
    private readonly IServerGateway _gateway;

    /// <summary>状态流订阅句柄（BCL Subscribe 返回，Dispose 时解除）。</summary>
    private IDisposable? _subscription;

    /// <summary>0=空闲，1=后台同步在途；用 Interlocked 抢占，避免重连风暴叠发多次同步。</summary>
    private int _running;

    private bool _started;

    public DocumentAutoSyncService(DocumentSyncService sync, IServerGateway gateway)
    {
        _sync = sync;
        _gateway = gateway;
    }

    /// <summary>开始观察连接状态（幂等；未连接时不产生任何网络流量）。</summary>
    public void Start()
    {
        if (_started)
        {
            return;
        }
        _started = true;

        // 只挂 IObserver（不引 System.Reactive 的 Subscribe(Action) 扩展，避免与 ReactiveUI 订阅歧义）
        _subscription = _gateway.ObserveState().Subscribe(new StateObserver(this));

        // W3 事件推送：文档变更广播到达后抖动回拉一次同步；推送只是提示，_running 单飞合并并发触发。
        _gateway.DocumentChangedReceived += OnDocumentChanged;
    }

    /// <summary>文档变更推送：0–5s 均匀随机抖动（设计 §6.5，防撞限流洪峰）后走同一条后台同步。</summary>
    private void OnDocumentChanged(DocumentChangedCommand command)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromMilliseconds(Random.Shared.Next(5001))).ConfigureAwait(false);
            SyncOnceInBackground();
        });
    }

    /// <summary>转 Online 时的一次后台增量同步（失败只记日志：文档不是启动关键路径）。</summary>
    private void SyncOnceInBackground()
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                DocSyncOutcome outcome = await _sync.SyncAsync().ConfigureAwait(false);
                if (!outcome.Success)
                {
                    AppLogger.Warn($"文档自动同步未完成：{outcome.ErrorMessage}", Source, category: LogCategory.External);
                }
                else if (outcome.Summary.Downloaded > 0 || outcome.Summary.Removed > 0)
                {
                    AppLogger.Info(
                        $"文档自动同步：新增/更新 {outcome.Summary.Downloaded}，清理 {outcome.Summary.Removed}，失败 {outcome.Summary.Failed}。",
                        Source, category: LogCategory.External);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"文档自动同步异常：{ex.Message}", ex, Source, category: LogCategory.External);
            }
            finally
            {
                Interlocked.Exchange(ref _running, 0);
            }
        });
    }

    public void Dispose()
    {
        _gateway.DocumentChangedReceived -= OnDocumentChanged;
        _subscription?.Dispose();
        _subscription = null;
    }

    /// <summary>状态观察器：只关心“上线”这一条边，其余状态忽略。</summary>
    private sealed class StateObserver(DocumentAutoSyncService owner) : IObserver<ServerConnectionState>
    {
        public void OnNext(ServerConnectionState value)
        {
            if (value == ServerConnectionState.Online)
            {
                owner.SyncOnceInBackground();
            }
        }

        public void OnError(Exception error) => AppLogger.Error($"文档自动同步状态流异常：{error.Message}", error, Source, category: LogCategory.External);

        public void OnCompleted()
        {
            // 网关退出时完流，无需处理
        }
    }
}
