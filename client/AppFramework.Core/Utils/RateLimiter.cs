using System.Diagnostics;

namespace AppFramework.Core.Utils
{
    public class RateLimiter : IDisposable
    {
        private readonly Stopwatch _stopwatch = new();
        private long _minIntervalTicks;
        private readonly object _lock = new();
        private bool _isDisposed;

        public RateLimiter(int minIntervalMs = 100)
        {
            SetInterval(minIntervalMs);
            _stopwatch.Start();
        }

        public void SetInterval(int minIntervalMs)
        {
            lock (_lock)
            {
                _minIntervalTicks = Math.Abs(minIntervalMs) * TimeSpan.TicksPerMillisecond;
                Monitor.PulseAll(_lock);
            }
        }

        // ==================== 同步方法 ====================

        public void WaitAndExecute(Action action)
        {
            WaitUntilReady();
            action?.Invoke();
        }

        public T WaitAndExecute<T>(Func<T> func)
        {
            WaitUntilReady();
            return func.Invoke();
        }

        // ==================== 异步方法 ====================

        /// <summary>
        /// 异步等待，直到距离上次执行超过了设定的间隔，然后执行异步方法
        /// </summary>
        public async Task WaitAndExecuteAsync(Func<Task> action)
        {
            await WaitUntilReadyAsync().ConfigureAwait(false);
            if (action != null)
            {
                await action().ConfigureAwait(false);
            }
        }

        /// <summary>
        /// 异步等待，直到距离上次执行超过了设定的间隔，然后执行异步方法并返回结果
        /// </summary>
        public async Task<T> WaitAndExecuteAsync<T>(Func<Task<T>> func)
        {
            await WaitUntilReadyAsync().ConfigureAwait(false);
            return await func().ConfigureAwait(false);
        }

        // ==================== 核心等待逻辑 ====================

        /// <summary>
        /// 同步核心等待：在锁内完成节流等待与计时器重置
        /// </summary>
        private void WaitUntilReady()
        {
            lock (_lock)
            {
                if (_isDisposed) return;

                while (true)
                {
                    long elapsedTicks = _stopwatch.ElapsedTicks;
                    long remainingTicks = _minIntervalTicks - elapsedTicks;

                    if (remainingTicks > 0)
                    {
                        int waitMs = (int)(remainingTicks / TimeSpan.TicksPerMillisecond);
                        if (waitMs > 0)
                        {
                            Monitor.Wait(_lock, waitMs);
                        }
                    }
                    else
                    {
                        break;
                    }
                }

                _stopwatch.Restart();
            }
        }

        /// <summary>
        /// 异步核心等待：用 Task.Delay 替代 Monitor.Wait，实现非阻塞等待
        /// </summary>
        private async Task WaitUntilReadyAsync()
        {
            while (true)
            {
                if (_isDisposed) return;

                int waitMs;
                lock (_lock)
                {
                    long elapsedTicks = _stopwatch.ElapsedTicks;
                    long remainingTicks = _minIntervalTicks - elapsedTicks;

                    if (remainingTicks <= 0)
                    {
                        // 时间已达到，重置计时器并退出
                        _stopwatch.Restart();
                        return;
                    }

                    waitMs = (int)(remainingTicks / TimeSpan.TicksPerMillisecond);
                }

                // 在锁外部等待，避免阻塞其他线程
                if (waitMs > 0)
                {
                    await Task.Delay(waitMs).ConfigureAwait(false);
                }
            }
        }

        public void Dispose()
        {
            _isDisposed = true;
            lock (_lock)
            {
                Monitor.PulseAll(_lock);
            }
            GC.SuppressFinalize(this);
        }
    }
}