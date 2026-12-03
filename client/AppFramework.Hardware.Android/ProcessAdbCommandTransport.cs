using System.ComponentModel;
using System.Diagnostics;
using System.Text;

namespace AppFramework.Hardware.Android;

/// <summary>使用 <see cref="Process"/> 和 <see cref="ProcessStartInfo.ArgumentList"/> 执行 ADB。</summary>
public sealed class ProcessAdbCommandTransport : IAdbCommandTransport
{
    private static readonly TimeSpan ProcessCleanupTimeout = TimeSpan.FromSeconds(2);
    private readonly string _adbPath;
    private int _disposed;

    /// <summary>创建进程传输。</summary>
    /// <param name="adbPath">ADB 可执行文件路径或 PATH 命令名。</param>
    public ProcessAdbCommandTransport(string adbPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(adbPath);
        _adbPath = adbPath;
    }

    /// <inheritdoc />
    public async Task<AdbCommandResult> ExecuteAsync(
        IReadOnlyList<string> arguments,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ValidateArguments(arguments);
        if (timeout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(timeout));
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        ProcessStartInfo startInfo = new()
        {
            FileName = _adbPath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process = new() { StartInfo = startInfo };
        Task<string>? standardOutputTask = null;
        Task<string>? standardErrorTask = null;
        bool exitedNormally = false;
        bool terminateCompleted = true;
        try
        {
            if (!process.Start())
            {
                throw new InvalidOperationException("ADB 进程未能启动。");
            }

            // 两个管道必须同时异步排空，避免 stderr/stdout 写满导致进程互锁。
            standardOutputTask = process.StandardOutput.ReadToEndAsync();
            standardErrorTask = process.StandardError.ReadToEndAsync();

            using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            Task exitTask = process.WaitForExitAsync(timeoutCts.Token);
            Task completionTask = Task.WhenAll(exitTask, standardOutputTask, standardErrorTask);
            await completionTask.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            exitedNormally = true;

            return new AdbCommandResult(
                process.ExitCode,
                await standardOutputTask.ConfigureAwait(false),
                await standardErrorTask.ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"ADB 命令超时（{timeout.TotalMilliseconds:0}ms）。");
        }
        finally
        {
            if (!exitedNormally && standardOutputTask is not null && standardErrorTask is not null)
            {
                terminateCompleted = await TerminateProcessTreeAsync(process).ConfigureAwait(false);
                try
                {
                    // 清理阶段的管道排水同样必须有界：adb 进程被杀后若有遗留子进程仍持有管道句柄，
                    // 无界等待会让该命令及其上层命令闸永远挂住（表现为流程卡死、急停也无法复位）。
                    await Task.WhenAll(standardOutputTask, standardErrorTask)
                        .WaitAsync(ProcessCleanupTimeout).ConfigureAwait(false);
                }
                catch
                {
                    // 清理阶段的读管道异常/超时不应掩盖原始超时、取消或启动错误。
                }
            }

            // Kill 自身超时（卡在子进程树）时不释放进程对象：交给终结器在 Kill 真正结束后回收句柄，
            // 避免 Dispose 与进行中的 Kill 并发操作同一句柄。
            if (terminateCompleted)
            {
                process.Dispose();
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        Interlocked.Exchange(ref _disposed, 1);
    }

    private static void ValidateArguments(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        if (arguments.Count == 0) throw new ArgumentException("ADB 参数不能为空。", nameof(arguments));
        foreach (string argument in arguments)
        {
            ArgumentException.ThrowIfNullOrEmpty(argument);
        }
    }

    /// <summary>
    /// 有界终止进程树。返回 false 表示 Kill 在限定时间内仍未返回（常见于 adb 派生的
    /// fork-server 子进程不响应终止），调用方据此放弃释放进程对象。
    /// </summary>
    private static async Task<bool> TerminateProcessTreeAsync(Process process)
    {
        bool terminateCompleted = true;
        try
        {
            // Kill(entireProcessTree) 会同步等待子进程退出，必须在有界时间内放弃，
            // 否则清理路径会把命令闸一起挂死。
            Task killTask = Task.Run(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch (InvalidOperationException)
                {
                    // 进程在检查与 Kill 之间已退出。
                }
                catch (Win32Exception)
                {
                    // 尽力终止。
                }
            });
            await killTask.WaitAsync(ProcessCleanupTimeout).ConfigureAwait(false);
        }
        catch
        {
            terminateCompleted = false;
        }

        try
        {
            await process.WaitForExitAsync().WaitAsync(ProcessCleanupTimeout).ConfigureAwait(false);
        }
        catch
        {
            // Dispose 前已尽力 Kill(entireProcessTree)。
        }

        return terminateCompleted;
    }
}
