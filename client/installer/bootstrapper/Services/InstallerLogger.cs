using System.IO;

namespace AppFramework.Installer.Services;

/// <summary>
/// 安装/卸载日志器。对齐 Inno [Code] 行为：带时间戳追加写文件，早期落 %TEMP%，
/// 安装目录确定后（等价 ssPostInstall）切到 {app}\installer.log。
/// 同时暴露 <see cref="LineLogged"/> 供向导 UI 实时滚动显示。
/// </summary>
public sealed class InstallerLogger
{
    private readonly object _sync = new();
    private string? _filePath;
    private string? _earlyPath;

    /// <summary>每写一行日志触发（用于 UI 实时显示）。参数为已格式化的整行文本。</summary>
    public event Action<string>? LineLogged;

    /// <summary>当前日志落点（可能为 null，表示仅内存/临时）。</summary>
    public string? FilePath => _filePath;

    /// <summary>把日志目标切到指定文件；目录不存在则创建。</summary>
    public void SetTargetFile(string path)
    {
        lock (_sync)
        {
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);
                _filePath = path;
            }
            catch
            {
                // 切换失败不阻断：后续行退回早期临时文件
                _filePath = _earlyPath ??= EarlyTempPath();
            }
        }
    }

    public void Info(string msg) => Write("INFO", msg);
    public void Warn(string msg) => Write("WARN", msg);
    public void Error(string msg) => Write("ERROR", msg);
    public void Error(string msg, Exception ex) => Write("ERROR", msg + " :: " + ex.Message);

    private void Write(string level, string msg)
    {
        string line = $"[{DateTime.Now:yyyy/MM/dd HH:mm:ss}] [{level}] {msg}";
        lock (_sync)
        {
            string target = _filePath ?? (_earlyPath ??= EarlyTempPath());
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.AppendAllText(target, line + Environment.NewLine);
            }
            catch
            {
                // 文件写失败也不能崩，仅通过事件反馈 UI
            }
        }
        LineLogged?.Invoke(line);
    }

    private static string EarlyTempPath()
    {
        string dir = Path.Combine(Path.GetTempPath(), "AppFramework-Setup");
        string name = $"Setup Log {DateTime.Now:yyyyMMddHHmmss}.txt";
        return Path.Combine(dir, name);
    }
}
