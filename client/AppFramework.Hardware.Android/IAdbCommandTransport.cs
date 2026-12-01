namespace AppFramework.Hardware.Android;

/// <summary>
/// 单次 ADB 进程传输。实现只负责启动进程、传参、异步读写和进程超时/取消清理，
/// 不持有设备命令节拍；设备层负责 <c>-s</c>、串行化和语义间隔。
/// </summary>
public interface IAdbCommandTransport : IDisposable
{
    /// <summary>启动一次 ADB 进程并等待其退出。</summary>
    /// <param name="arguments">完整 ADB 参数，不经 shell 拼接。</param>
    /// <param name="timeout">进程级超时；超时应终止整个进程树并抛出 <see cref="TimeoutException"/>。</param>
    /// <param name="cancellationToken">调用方取消令牌；取消时同样终止整个进程树。</param>
    /// <returns>退出码及标准输出/错误。</returns>
    Task<AdbCommandResult> ExecuteAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default);
}
