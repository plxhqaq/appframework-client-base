namespace AppFramework.Core.Utils
{
    /// <summary>
    /// 重试与退避的统一实现（阶段 4 D2）。
    /// 收口前仓库里各写了一套：MQTT 重连（指数 + 抖动）、服务器网关重连（指数）、
    /// 硬件重连巡检（把下次尝试秒数记进字典的倍增退避）、配置文件读写（固定间隔重试，同步与异步各一份）。
    /// 判据与封顶互不相同，改一处容易漏另一处，故集中成三个纯计算 + 两个重试循环。
    /// <para>
    /// 未引入 Polly：这些需求只有"退避取多少"和"重试几次"两件事，几十行可写完并可单测；
    /// 引包则要动 <c>Directory.Packages.props</c>、离线还原与安装包裁剪清单，收益不抵成本（阶段 4 决策）。
    /// </para>
    /// </summary>
    public static class RetryPolicy
    {
        /// <summary>指数位移上限：再大的尝试次数一律按封顶值处理，避免 <c>Math.Pow</c> 溢出成无穷大</summary>
        private const int MaxShift = 30;

        /// <summary>
        /// 指数退避：第 <paramref name="attempt"/> 次尝试（自 1 起）等待 <paramref name="baseDelay"/> × 2^(attempt-1)，
        /// 封顶 <paramref name="maxDelay"/>。<paramref name="attempt"/> 小于 1 时按首次处理，只返回基数。
        /// <paramref name="jitter"/> 为 true 时再乘 0.5x~1.5x 的随机抖动，让多个客户端同时掉线后
        /// 不至于齐刷刷在同一时刻重连（因此抖动后的值可能略超 <paramref name="maxDelay"/>，最多 1.5 倍）。
        /// </summary>
        /// <param name="baseDelay">首次退避时长</param>
        /// <param name="attempt">第几次尝试（自 1 起）</param>
        /// <param name="maxDelay">退避封顶</param>
        /// <param name="jitter">是否叠加 ±50% 抖动</param>
        /// <returns>本次应等待的时长，保证非负</returns>
        public static TimeSpan ExponentialBackoff(TimeSpan baseDelay, int attempt, TimeSpan maxDelay, bool jitter = false)
        {
            int shift = attempt <= 1 ? 0 : Math.Min(attempt - 1, MaxShift);
            double seconds = baseDelay.TotalSeconds * Math.Pow(2, shift);

            // 溢出或超出封顶都取封顶；负基数（配置被人为写坏）取 0，免得 Task.Delay 直接抛
            if (double.IsInfinity(seconds) || seconds > maxDelay.TotalSeconds)
            {
                seconds = Math.Max(maxDelay.TotalSeconds, 0d);
            }
            else if (seconds < 0d)
            {
                seconds = 0d;
            }

            if (jitter)
            {
                seconds *= 0.5 + Random.Shared.NextDouble();
            }

            return TimeSpan.FromSeconds(seconds);
        }

        /// <summary>
        /// 状态化调度用的上一轮 → 下一轮退避秒数：没有上一轮（&lt;= 0）取基数，否则倍增并封顶。
        /// 适用于「不在重试循环里等待，而是把下次尝试时间记进字典」的巡检型退避。
        /// </summary>
        /// <param name="previousSeconds">上一轮退避秒数，0 表示尚无记录</param>
        /// <param name="baseSeconds">起始秒数</param>
        /// <param name="maxSeconds">封顶秒数</param>
        /// <returns>本轮应退避的秒数</returns>
        public static int NextBackoffSeconds(int previousSeconds, int baseSeconds, int maxSeconds)
        {
            if (previousSeconds <= 0)
            {
                return Math.Min(baseSeconds, maxSeconds);
            }

            // 倍增前挡住溢出：上一轮已接近 int 上限时直接取封顶
            if (previousSeconds > maxSeconds / 2)
            {
                return maxSeconds;
            }

            return Math.Min(previousSeconds * 2, maxSeconds);
        }

        /// <summary>
        /// 固定间隔重试（同步）。<paramref name="shouldRetry"/> 判定不了的异常一律立即上抛，
        /// 尝试次数用尽后上抛最后一次异常（不包装）。
        /// </summary>
        /// <param name="action">业务动作</param>
        /// <param name="maxAttempts">最多尝试次数（含首次），小于 1 按 1 处理</param>
        /// <param name="delayMilliseconds">每次重试前的固定等待</param>
        /// <param name="shouldRetry">异常是否可重试</param>
        public static T Retry<T>(Func<T> action, int maxAttempts, int delayMilliseconds, Func<Exception, bool> shouldRetry)
        {
            ArgumentNullException.ThrowIfNull(action);
            ArgumentNullException.ThrowIfNull(shouldRetry);
            int attempts = Math.Max(maxAttempts, 1);

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return action();
                }
                catch (Exception ex) when (attempt < attempts && shouldRetry(ex))
                {
                    Thread.Sleep(delayMilliseconds);
                }
            }
        }

        /// <summary>
        /// 固定间隔重试（异步）。语义与 <see cref="Retry{T}"/> 一致，额外在
        /// <paramref name="cancellationToken"/> 已取消时不再等待重试、直接上抛当前异常，
        /// 避免取消之后还白等几轮退避。
        /// </summary>
        /// <param name="action">业务动作</param>
        /// <param name="maxAttempts">最多尝试次数（含首次），小于 1 按 1 处理</param>
        /// <param name="delayMilliseconds">每次重试前的固定等待</param>
        /// <param name="shouldRetry">异常是否可重试</param>
        /// <param name="cancellationToken">取消令牌</param>
        public static async Task<T> RetryAsync<T>(
            Func<Task<T>> action,
            int maxAttempts,
            int delayMilliseconds,
            Func<Exception, bool> shouldRetry,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(action);
            ArgumentNullException.ThrowIfNull(shouldRetry);
            int attempts = Math.Max(maxAttempts, 1);

            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    return await action().ConfigureAwait(false);
                }
                catch (Exception ex) when (attempt < attempts && !cancellationToken.IsCancellationRequested && shouldRetry(ex))
                {
                    await Task.Delay(delayMilliseconds, cancellationToken).ConfigureAwait(false);
                }
            }
        }
    }
}
