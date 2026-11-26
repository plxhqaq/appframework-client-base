using System.Timers;
using Timer = System.Timers.Timer;

namespace AppFramework.Service.Login;

/// <summary>
/// 单次密钥临时会话计时器：依 <see cref="ExpiresAt"/> 起一次性定时器，到点触发 <see cref="Expired"/>。
/// 采用 <see cref="System.Timers.Timer"/>（与既有 <c>SysSharedResources</c> 自动退出计时同风格），
/// 回调在线程池触发，订阅方需自行 marshal 回 UI 线程。
/// </summary>
public sealed class SingleLoginSession : IDisposable
{
    private readonly Timer _timer;
    private int _completed;

    /// <summary>会话到期时刻。</summary>
    public DateTimeOffset ExpiresAt { get; }

    /// <summary>到点（或提前判定已过期）时触发一次。</summary>
    public event Action? Expired;

    public SingleLoginSession(DateTimeOffset expiresAt)
    {
        ExpiresAt = expiresAt;
        _timer = new Timer
        {
            AutoReset = false,
        };
        _timer.Elapsed += OnElapsed;

        TimeSpan due = ExpiresAt - DateTimeOffset.Now;
        if (due <= TimeSpan.Zero)
        {
            // 已过期：立即异步触发一次到期回调（保持与定时路径一致的线程语义）。
            _ = Task.Run(() => RaiseExpired());
        }
        else
        {
            // Timer.Interval 上限为 int 毫秒范围内；超长钳制到 ~24 天足够覆盖 60min 场景。
            _timer.Interval = Math.Min(due.TotalMilliseconds, int.MaxValue);
            _timer.Start();
        }
    }

    /// <summary>剩余时间（过期后为 <see cref="TimeSpan.Zero"/>）。</summary>
    public TimeSpan Remaining
    {
        get
        {
            TimeSpan r = ExpiresAt - DateTimeOffset.Now;
            return r > TimeSpan.Zero ? r : TimeSpan.Zero;
        }
    }

    /// <summary>取消倒计时（手动登出时调用，避免到期再次触发）。</summary>
    public void Cancel()
    {
        _timer.Stop();
    }

    private void OnElapsed(object? sender, ElapsedEventArgs e)
    {
        RaiseExpired();
    }

    private void RaiseExpired()
    {
        // 只触发一次，防竞态重复登出。
        if (Interlocked.Exchange(ref _completed, 1) == 0)
        {
            _timer.Stop();
            Expired?.Invoke();
        }
    }

    public void Dispose()
    {
        _timer.Elapsed -= OnElapsed;
        _timer.Dispose();
    }
}
