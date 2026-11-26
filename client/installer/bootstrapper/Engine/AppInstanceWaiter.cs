namespace AppFramework.Installer.Engine;

/// <summary>
/// 等待主应用单实例互斥体释放，等价 Inno 的 CloseApplications=yes 语义。
/// 主应用持有名为 <c>{ProcessName}-{AppGuid}-{branch}</c> 的 Mutex（App.xaml.cs，按安装分支隔离）。
/// ST-12 在线更新时，应用侧拉起安装后会延时优雅退出释放锁，故实际争用窗口很短；
/// 这里给有界等待，超时后按模式决定是否提示/继续，绝不无限阻塞（对齐风险控制方案）。
/// <para>
/// 升级兼容：旧版只持无后缀名，故同时探测旧名；否则升级旧版时会把“应用仍在运行”漏判。
/// </para>
/// </summary>
public static class AppInstanceWaiter
{
    /// <summary>
    /// 等待应用实例退出（本分支 + 旧版无后缀互斥体）。
    /// </summary>
    /// <param name="timeout">最长等待时长（建议 GUI 30s、静默 20s）。</param>
    /// <param name="onStillRunning">超时仍未释放时的回调（GUI 可提示关闭应用；静默仅记日志）。</param>
    /// <param name="branch">本次操作的分支（决定互斥体名）；null 按 full 处理。</param>
    /// <returns>true=互斥体已不存在/已释放（可安全写文件）；false=超时仍被占用。</returns>
    public static bool WaitForExit(TimeSpan timeout, Action? onStillRunning = null, string? branch = null)
    {
        DateTime deadline = DateTime.UtcNow + timeout;
        string[] names = MutexNamesFor(branch);
        do
        {
            if (!AnyExists(names))
                return true;
            Thread.Sleep(500);
        }
        while (DateTime.UtcNow < deadline);

        onStillRunning?.Invoke();
        return !AnyExists(names);
    }

    /// <summary>本分支互斥体 + 旧版无后缀名（旧进程升级兼容）；两者相同时去重。</summary>
    private static string[] MutexNamesFor(string? branch)
    {
        string branchName = BranchPaths.AppMutexNameFor(branch);
        return string.Equals(branchName, InstallerConstants.AppMutexName, StringComparison.OrdinalIgnoreCase)
            ? [branchName]
            : [branchName, InstallerConstants.AppMutexName];
    }

    /// <summary>任一互斥体被持有即视为应用可能仍在运行（用于卸载/升级前等待）。</summary>
    public static bool AnyExists(IReadOnlyList<string> names)
    {
        foreach (string name in names)
        {
            if (Exists(name)) return true;
        }
        return false;
    }

    /// <summary>探测旧版无后缀互斥体当前是否被持有（保留给既有调用/测试）。</summary>
    public static bool Exists() => Exists(InstallerConstants.AppMutexName);

    /// <summary>探测指定互斥体当前是否被持有（存在即视为应用可能在运行）。</summary>
    public static bool Exists(string name)
    {
        try
        {
            using Mutex? m = Mutex.OpenExisting(name);
            // 能打开即说明命名对象存在；尝试短暂等待判断是否被持有
            bool signaled = m.WaitOne(TimeSpan.FromMilliseconds(200));
            if (signaled)
                m.ReleaseMutex();
            return true;
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return false;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // ERROR_FILE_NOT_FOUND：对象不存在 → 应用未运行
            return false;
        }
        catch (TimeoutException)
        {
            return true;
        }
    }
}
