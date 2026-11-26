using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;

namespace AppFramework.Installer.Tests;

/// <summary>
/// 需求3 / C4：发布上传脚本 <c>client\installer\publish-manifest.ps1</c> 的同源性护栏。
///
/// 真实调用脚本的 <c>-WhatIf</c>（不联网、不发请求），锁三件事：
/// ① 清单里的 branch/version/fileName/sha256 被原样采纳，且集合上报取自 components.manifest.json 的 family；
/// ② 本地文件哈希与清单不一致 → 失败（防「清单与包不同源」上线）；
/// ③ fileName 与 branch/version 推导值不一致 → 失败（防把 A 包按 B 版本上传的错配）。
/// </summary>
public sealed class PublishManifestScriptTests : IDisposable
{
    private readonly string _workDir = Path.Combine(Path.GetTempPath(), "appfw-publish", Guid.NewGuid().ToString("N"));

    public PublishManifestScriptTests() => Directory.CreateDirectory(_workDir);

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
    public void WhatIf_ValidManifest_PrintsBranchVersionAndHash_WithoutCredentials()
    {
        (string manifestPath, string sha) = WriteFixture("torque", "1.0.0.211");

        (int exitCode, string stdout, string stderr) = RunPublish(manifestPath, "-WhatIf");

        Assert.True(exitCode == 0, $"publish-manifest.ps1 -WhatIf 失败（exit={exitCode}）：{stderr}{stdout}");
        Assert.Contains("Setup-torque-1.0.0.211.exe", stdout, StringComparison.Ordinal);
        Assert.Contains("1.0.0.211", stdout, StringComparison.Ordinal);
        Assert.Contains(sha, stdout, StringComparison.Ordinal);
        // 集合上报来自 components.manifest.json 的 torque family（与构建裁剪同源）
        Assert.Contains("TorqueTest", stdout, StringComparison.Ordinal);
        Assert.Contains("VirtualPosition", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void WhatIf_FullFamily_ReportsEmptySets()
    {
        (string manifestPath, _) = WriteFixture("full", "1.0.0.300", fileName: "Setup-full-1.0.0.300.exe");

        (int exitCode, string stdout, string stderr) = RunPublish(manifestPath, "-WhatIf");

        Assert.True(exitCode == 0, $"publish-manifest.ps1 -WhatIf 失败（exit={exitCode}）：{stderr}{stdout}");
        // full = 空集合（服务端语义：空集合 = 全功能）；脚本必须显式上报 [] 而不是省略
        Assert.Contains("modules=[] hardware=[]", stdout, StringComparison.Ordinal);
    }

    [Fact]
    public void HashMismatch_IsRejected()
    {
        (string manifestPath, _) = WriteFixture("torque", "1.0.0.211", shaOverride: new string('0', 64));

        (int exitCode, string stdout, string stderr) = RunPublish(manifestPath, "-WhatIf");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("sha256", stdout + stderr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void FileNameNotMatchingBranchAndVersion_IsRejected()
    {
        // 清单被手工改过：文件名版本与 productVersion 不一致
        (string manifestPath, _) = WriteFixture("torque", "1.0.0.211", fileName: "Setup-torque-9.9.9.9.exe");

        (int exitCode, string stdout, string stderr) = RunPublish(manifestPath, "-WhatIf");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("fileName", stdout + stderr, StringComparison.Ordinal);
    }

    // ===== 辅助 =====

    private (string ManifestPath, string Sha) WriteFixture(
        string branch, string version, string? fileName = null, string? shaOverride = null)
    {
        fileName ??= $"Setup-{branch}-{version}.exe";
        string exePath = Path.Combine(_workDir, fileName);
        File.WriteAllBytes(exePath, "installer-bytes"u8.ToArray());

        string sha = shaOverride
            ?? Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exePath))).ToLowerInvariant();

        var manifest = new Dictionary<string, object?>
        {
            ["product"] = "AppFramework",
            ["version"] = version,
            ["productVersion"] = version,
            ["gitVersion"] = "1.0.0-211",
            ["gitBranch"] = "master",
            ["branch"] = branch,
            ["gitCommit"] = "998f5c1",
            ["buildTime"] = "2025-01-01T00:00:00Z",
            ["fileName"] = fileName,
            ["sha256"] = sha,
        };

        string manifestPath = Path.Combine(_workDir, "build-manifest.json");
        File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
        return (manifestPath, sha);
    }

    private static (int ExitCode, string StdOut, string StdErr) RunPublish(string manifestPath, params string[] extraArgs)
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
                     "-ManifestPath", manifestPath,
                     "-ServerUrl", "http://127.0.0.1:5999",
                 })
        {
            psi.ArgumentList.Add(arg);
        }
        foreach (string arg in extraArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 powershell 进程");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(120_000), "publish-manifest.ps1 超时（120s）");
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    private static string ScriptPath() =>
        Path.Combine(RepoRoot(), "client", "installer", "publish-manifest.ps1");

    /// <summary>仓库根：从测试输出目录向上查找（bin\Debug\net10.0-… → …\client → 根）。</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "client", "installer", "publish-manifest.ps1")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            $"未能从 {AppContext.BaseDirectory} 向上定位仓库根（client\\installer\\publish-manifest.ps1）");
    }
}
