namespace AppFramework.Communication.WebApi.Common
{
    /// <summary>
    /// Token 获取结果
    /// </summary>
    /// <param name="Token">Token 值，获取失败时为 null 或空</param>
    /// <param name="ExpiresInSeconds">有效期（秒）。小于等于 0 表示服务端未告知有效期</param>
    internal readonly record struct TokenInfo(string? Token, int ExpiresInSeconds);

    /// <summary>
    /// 轻量 Token 缓存：按需获取、到期自动刷新。
    /// 并发调用下只会发起一次刷新请求（单飞），避免多个线程同时打 Token 接口。
    /// Token 只保存在内存中，不落盘，避免凭据写入磁盘以及重启后使用过期 Token。
    /// </summary>
    internal sealed class TokenManager
    {
        /// <summary>
        /// 提前刷新的安全余量，避免用到刚好过期的 Token
        /// </summary>
        private const int ExpirySafetyMarginSeconds = 30;

        private readonly Func<CancellationToken, Task<TokenInfo>> _fetcher;
        private readonly SemaphoreSlim _gate = new(1, 1);

        private string? _token;
        private DateTimeOffset _expiresAt = DateTimeOffset.MinValue;

        public TokenManager(Func<CancellationToken, Task<TokenInfo>> fetcher)
        {
            _fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
        }

        /// <summary>
        /// 当前是否已有未过期的 Token
        /// </summary>
        public bool HasValidToken => _token is not null && DateTimeOffset.UtcNow < _expiresAt;

        /// <summary>
        /// 获取可用 Token。缓存有效时直接返回，否则请求 Token 接口。
        /// </summary>
        /// <returns>Token 值，获取失败时返回 null</returns>
        public async Task<string?> GetAsync(CancellationToken cancellationToken = default)
        {
            string? cached = _token;
            if (cached is not null && DateTimeOffset.UtcNow < _expiresAt)
            {
                return cached;
            }

            await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                // 双重检查：等锁期间可能已被其他调用刷新过
                if (_token is not null && DateTimeOffset.UtcNow < _expiresAt)
                {
                    return _token;
                }

                TokenInfo info = await _fetcher(cancellationToken).ConfigureAwait(false);
                if (string.IsNullOrEmpty(info.Token))
                {
                    return null;
                }

                _token = info.Token;
                _expiresAt = info.ExpiresInSeconds > 0
                    ? DateTimeOffset.UtcNow.AddSeconds(ResolveEffectiveLifetime(info.ExpiresInSeconds))
                    : DateTimeOffset.MaxValue;
                return _token;
            }
            finally
            {
                _gate.Release();
            }
        }

        /// <summary>
        /// 作废缓存的 Token，下次获取时强制重新请求。用于怀疑 Token 已过期时。
        /// </summary>
        public void Invalidate()
        {
            _token = null;
            _expiresAt = DateTimeOffset.MinValue;
        }

        /// <summary>
        /// 扣除安全余量后的实际缓存时长；有效期本身很短时按一半计算，避免出现负数导致每次都重新请求
        /// </summary>
        private static double ResolveEffectiveLifetime(int expiresInSeconds)
        {
            return Math.Max(expiresInSeconds - ExpirySafetyMarginSeconds, expiresInSeconds / 2.0);
        }
    }
}
