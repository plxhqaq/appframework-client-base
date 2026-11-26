using System.Diagnostics;
using System.Text.Json;

namespace AppFramework.Installer.Tests;

/// <summary>
/// 需求3 / C4：产品版本解析脚本 <c>client\tools\resolve-gitversion.ps1</c> 的显式覆盖路径。
///
/// 真实调用脚本（子进程），锁三件事：
/// ① <c>-Version X.Y.Z.N</c> 原样采纳，<c>VersionSource=manual</c>（离线机/回滚路径）；
/// ② 非四段版本 → 失败（防止三段/pre­release 文本流入 FileVersion）；
/// ③ 段值超过 65535 → 失败（Windows 文件版本上限）。
/// 注：GitVersion 自动路径依赖仓库 .git 与本地工具，属于「本机 git 历史」而非代码契约，
/// 不在此断言（CI 由 workflow 的 Resolve product version 步骤覆盖）。
/// </summary>
public sealed class ResolveGitVersionScriptTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "appfw-version", Guid.NewGuid().ToString("N"));

    public ResolveGitVersionScriptTests() => Directory.CreateDirectory(_workDir);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_workDir)) Directory.Delete(_workDir, recursive: true);
        }
        catch
        {
            // 临时目录清理尽力而为
        }
    }

    [Fact]
    public void ExplicitVersion_IsAdoptedAsManualSource()
    {
        string jsonPath = Path.Combine(_workDir, "version.json");

        (int exitCode, string stdout, string stderr) =
            RunResolve("-Version", "1.2.3.4", "-OutputJson", jsonPath);

        Assert.True(exitCode == 0, $"resolve-gitversion.ps1 失败（exit={exitCode}）：{stderr}{stdout}");
        Assert.True(File.Exists(jsonPath));

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(jsonPath));
        Assert.Equal("1.2.3.4", doc.RootElement.GetProperty("productVersion").GetString());
        Assert.Equal("manual", doc.RootElement.GetProperty("versionSource").GetString());
        // GitCommit 来自本机 git（离线机可能为 unknown），但字段必须存在
        Assert.True(doc.RootElement.TryGetProperty("gitCommit", out _));
    }

    [Theory]
    [InlineData("1.2.3")]        // 三段
    [InlineData("1.2.3-rc.1")]   // 预发布文本
    [InlineData("1.2.3.70000")]  // 超过 65535
    public void InvalidVersion_IsRejected(string version)
    {
        (int exitCode, string stdout, string stderr) =
            RunResolve("-Version", version, "-OutputJson", Path.Combine(_workDir, "bad.json"));

        Assert.NotEqual(0, exitCode);
        Assert.False(File.Exists(Path.Combine(_workDir, "bad.json")), "非法版本不得产出 JSON（禁止产出坏包）");
        Assert.False(string.IsNullOrWhiteSpace(stderr + stdout));
    }

    // ===== 辅助 =====

    private static (int ExitCode, string StdOut, string StdErr) RunResolve(params string[] args)
    {
        var psi = new ProcessStartInfo("powershell")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (string arg in new[]
                 {
                     "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", ScriptPath(),
                 })
        {
            psi.ArgumentList.Add(arg);
        }
        foreach (string arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 powershell 进程");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(120_000), "resolve-gitversion.ps1 超时（120s）");
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string ScriptPath() =>
        Path.Combine(RepoRoot(), "client", "tools", "resolve-gitversion.ps1");

    /// <summary>仓库根：从测试输出目录向上查找（bin\Debug\net10.0-… → …\client → 根）。</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "client", "tools", "resolve-gitversion.ps1")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"未能从 {AppContext.BaseDirectory} 向上定位仓库根（client\\tools\\resolve-gitversion.ps1）");
    }
}
