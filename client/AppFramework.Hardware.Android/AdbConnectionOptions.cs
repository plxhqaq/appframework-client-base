namespace AppFramework.Hardware.Android;

/// <summary>ADB 连接、进程超时与统一命令节拍参数。</summary>
public sealed class AdbConnectionOptions
{
    /// <summary>显式目标序列号；禁止空白或自动选择第一台设备。</summary>
    public string SerialNumber { get; init; } = string.Empty;

    /// <summary>ADB 可执行文件路径；随应用分发路径不存在时回退到 PATH 中的 adb。</summary>
    public string AdbPath { get; init; } = ResolveDefaultAdbPath();

    /// <summary>单条 ADB 指令等待主板反馈的超时（含 adb 进程执行时间），必须大于 0。</summary>
    public int CommandTimeoutMs { get; init; } = 5000;

    /// <summary>统一最小指令间隔（从上一条收到反馈后起算），必须大于或等于 0。</summary>
    public int DefaultIntervalMs { get; init; } = 800;

    /// <summary>
    /// 单条指令的外层看门狗上限（含命令闸排队、瞬时失败重连重发与进程清理），必须大于反馈超时。
    /// 测试引擎据此在 ADB 链路异常滞留时强制结束本轮，避免工位永久停留在测试中。
    /// </summary>
    public int CommandWatchdogMs { get; init; } = 60000;

    /// <summary>单条 ADB 指令的反馈超时。</summary>
    public TimeSpan CommandTimeout => TimeSpan.FromMilliseconds(CommandTimeoutMs);

    /// <summary>单条 ADB 指令的外层看门狗上限。</summary>
    public TimeSpan CommandWatchdog => TimeSpan.FromMilliseconds(CommandWatchdogMs);

    /// <summary>验证显式序列号、超时、节拍与看门狗配置。</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(SerialNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(AdbPath);
        if (CommandTimeoutMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(CommandTimeoutMs), CommandTimeoutMs, "命令超时必须大于 0ms。");
        }

        if (DefaultIntervalMs < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(DefaultIntervalMs), DefaultIntervalMs, "命令间隔必须大于或等于 0ms。");
        }

        if (CommandWatchdogMs <= CommandTimeoutMs)
        {
            throw new ArgumentOutOfRangeException(nameof(CommandWatchdogMs), CommandWatchdogMs, "看门狗上限必须大于指令反馈超时。");
        }
    }

    private static string ResolveDefaultAdbPath()
    {
        string bundledPath = Path.Combine(AppContext.BaseDirectory, "adb", "adb.exe");
        return File.Exists(bundledPath) ? bundledPath : "adb";
    }
}
