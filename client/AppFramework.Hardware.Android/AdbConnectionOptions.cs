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

    /// <summary>设备统一最小指令间隔（从上一条收到反馈后起算），必须大于或等于 0。</summary>
    public int DefaultIntervalMs { get; init; } = 800;

    /// <summary>Read 语义最小指令间隔（从上一条收到反馈后起算），必须大于或等于 0。</summary>
    public int ReadIntervalMs { get; init; } = 500;

    /// <summary>Write 语义最小指令间隔（从上一条收到反馈后起算），必须大于或等于 0。</summary>
    public int WriteIntervalMs { get; init; } = 800;

    /// <summary>Special 语义最小指令间隔（从上一条收到反馈后起算），必须大于或等于 0。</summary>
    public int SpecialIntervalMs { get; init; } = 1000;

    /// <summary>单条 ADB 指令的反馈超时。</summary>
    public TimeSpan CommandTimeout => TimeSpan.FromMilliseconds(CommandTimeoutMs);

    /// <summary>验证显式序列号、超时和全部节拍配置。</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(SerialNumber);
        ArgumentException.ThrowIfNullOrWhiteSpace(AdbPath);
        if (CommandTimeoutMs <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(CommandTimeoutMs), CommandTimeoutMs, "命令超时必须大于 0ms。");
        }

        ValidateInterval(DefaultIntervalMs, nameof(DefaultIntervalMs));
        ValidateInterval(ReadIntervalMs, nameof(ReadIntervalMs));
        ValidateInterval(WriteIntervalMs, nameof(WriteIntervalMs));
        ValidateInterval(SpecialIntervalMs, nameof(SpecialIntervalMs));
    }

    private static void ValidateInterval(int value, string name)
    {
        if (value < 0)
        {
            throw new ArgumentOutOfRangeException(name, value, "命令间隔必须大于或等于 0ms。");
        }
    }

    private static string ResolveDefaultAdbPath()
    {
        string bundledPath = Path.Combine(AppContext.BaseDirectory, "adb", "adb.exe");
        return File.Exists(bundledPath) ? bundledPath : "adb";
    }
}
