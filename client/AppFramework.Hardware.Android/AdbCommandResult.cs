namespace AppFramework.Hardware.Android;

/// <summary>一次 ADB 进程执行结果。</summary>
/// <param name="ExitCode">进程退出码。</param>
/// <param name="StandardOutput">标准输出原样文本。</param>
/// <param name="StandardError">标准错误原样文本。</param>
public sealed record AdbCommandResult(int ExitCode, string StandardOutput, string StandardError)
{
    /// <summary>ADB 进程是否成功退出。</summary>
    public bool IsSuccess => ExitCode == 0;
}
