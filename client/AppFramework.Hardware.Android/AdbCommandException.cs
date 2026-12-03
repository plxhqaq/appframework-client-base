namespace AppFramework.Hardware.Android;

/// <summary>ADB 进程非零退出或设备层判定命令执行失败。</summary>
public sealed class AdbCommandException : Exception
{
    /// <summary>创建 ADB 命令执行失败。</summary>
    /// <param name="exitCode">ADB 进程退出码。</param>
    /// <param name="standardOutput">标准输出。</param>
    /// <param name="standardError">标准错误。</param>
    public AdbCommandException(int exitCode, string standardOutput, string standardError)
        : base($"ADB 命令失败（退出码 {exitCode}）：{DescribeError(standardError, standardOutput)}")
    {
        ExitCode = exitCode;
        StandardOutput = standardOutput;
        StandardError = standardError;
    }

    /// <summary>ADB 进程退出码。</summary>
    public int ExitCode { get; }

    /// <summary>标准输出。</summary>
    public string StandardOutput { get; }

    /// <summary>标准错误。</summary>
    public string StandardError { get; }

    /// <summary>
    /// 是否为可重试的瞬时连接类失败（设备刚上电/USB 重枚举导致的 not found / offline / unauthorized 等）。
    /// </summary>
    public bool IsTransientConnectionFailure
    {
        get
        {
            string text = StandardError + "\n" + StandardOutput;
            return text.Contains("device not found", StringComparison.OrdinalIgnoreCase)
                || text.Contains("device offline", StringComparison.OrdinalIgnoreCase)
                || text.Contains("no devices", StringComparison.OrdinalIgnoreCase)
                || text.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                || text.Contains("device still authorizing", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string DescribeError(string standardError, string standardOutput)
    {
        string detail = !string.IsNullOrWhiteSpace(standardError) ? standardError : standardOutput;
        return string.IsNullOrWhiteSpace(detail) ? "未提供错误详情" : detail.Trim();
    }
}
