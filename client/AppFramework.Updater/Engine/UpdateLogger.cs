using System.Diagnostics;

namespace AppFramework.Updater.Engine;

/// <summary>更新器日志：同时写控制台与 <c>{app}\Temp\updater-{timestamp}.log</c>（临时区，可随时清理）。</summary>
internal sealed class UpdateLogger : IDisposable
{
    private readonly object _gate = new();
    private readonly StreamWriter? _file;

    private UpdateLogger(StreamWriter? file) => _file = file;

    /// <summary>创建日志器；日志目录不可写时降级为仅控制台（不阻断更新）。</summary>
    public static UpdateLogger Create(string? logFilePath)
    {
        Console.WriteLine($"[Updater] 日志：{logFilePath}");
        if (string.IsNullOrWhiteSpace(logFilePath))
        {
            return new UpdateLogger(null);
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(logFilePath)!);
            var writer = new StreamWriter(logFilePath, append: true) { AutoFlush = true };
            return new UpdateLogger(writer);
        }
        catch (IOException)
        {
            return new UpdateLogger(null);
        }
    }

    public void Info(string message) => Write("INFO", message);
    public void Warn(string message) => Write("WARN", message);
    public void Error(string message) => Write("ERROR", message);

    private void Write(string level, string message)
    {
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {message}";
        Console.WriteLine(line);
        lock (_gate)
        {
            _file?.WriteLine(line);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _file?.Dispose();
        }
    }
}

/// <summary>
/// 等待本体退出：优先按 <c>--wait-pid</c> 等待进程退出，其次按分支互斥体判定（复刻 bootstrapper 语义的本地副本）。
/// 本体在拉起更新器后延时优雅退出，实际争用窗口很短，这里做有界等待，绝不无限阻塞。
/// </summary>
internal static class AppInstanceWaiter
{
    public static bool WaitForExit(int pid, string? branch, TimeSpan timeout)
    {
        DateTime deadline = DateTime.UtcNow + timeout;

        // ① 目标 PID：进程消失即视为退出（找不到进程 = 已退出）。
        if (pid > 0)
        {
            while (DateTime.UtcNow < deadline)
            {
                if (!ProcessExists(pid))
                {
                    break;
                }
                Thread.Sleep(300);
            }
            if (ProcessExists(pid))
            {
                return false;
            }
        }

        // ② 互斥体：分支名 + 无后缀旧名，均未被持有才放行（防同机另一实例占用文件）。
        string[] names = MutexNamesFor(branch);
        while (DateTime.UtcNow < deadline)
        {
            if (!AnyMutexExists(names))
            {
                return true;
            }
            Thread.Sleep(300);
        }
        return !AnyMutexExists(names);
    }

    private static string[] MutexNamesFor(string? branch)
    {
        string prefix = UpdaterConstants.AppMutexNamePrefix;
        string normalized = NormalizeBranch(branch);
        string branchName = prefix + "-" + normalized;
        return normalized.Equals("full", StringComparison.OrdinalIgnoreCase)
            // full 无历史后缀差异：仍带上无后缀旧名兼容
            ? [branchName, prefix]
            : [branchName, prefix];
    }

    /// <summary>分支名规范化：与 <c>BranchPaths.Normalize</c>/主应用一致（此处更新器只需稳定拼名，宽松处理即可）。</summary>
    private static string NormalizeBranch(string? branch)
    {
        if (string.IsNullOrWhiteSpace(branch))
        {
            return "full";
        }
        string trimmed = branch.Trim();
        char[] chars = trimmed.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            {
                chars[i] = '_';
            }
        }
        string normalized = new(chars);
        return normalized.Length == 0 ? "full" : normalized;
    }

    private static bool ProcessExists(int pid)
    {
        try
        {
            using Process? p = Process.GetProcessById(pid);
            return !p.HasExited;
        }
        catch (ArgumentException)
        {
            return false; // 进程不存在
        }
        catch (InvalidOperationException)
        {
            return false; // 已退出
        }
    }

    private static bool AnyMutexExists(string[] names)
    {
        foreach (string name in names)
        {
            try
            {
                using Mutex? m = Mutex.OpenExisting(name);
                bool signaled = m.WaitOne(TimeSpan.FromMilliseconds(150));
                if (signaled)
                {
                    m.ReleaseMutex();
                }
                return true; // 对象存在 → 视为可能仍在运行
            }
            catch (WaitHandleCannotBeOpenedException)
            {
                // 该名字不存在，继续探测下一个
            }
            catch (Exception)
            {
                // 其它异常保守视为存在
                return true;
            }
        }
        return false;
    }
}
