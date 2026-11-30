using System.Diagnostics;
using System.Text.Json;

namespace AppFramework.Installer.Tests;

/// <summary>
/// 需求3（分支物理裁剪）构建期契约：真实调用构建脚本所用的同一个
/// <c>client\installer\scripts\trim-manifest.ps1</c>（不重写裁剪逻辑，避免测试与脚本各写一份）。
/// 锁：torque/hipot 包 families 只剩本 family；full 保留全部；旧值 default 映射 full；
/// 未知分支必须失败且不产出文件（禁止产出坏包）；裁剪不得误删 components/steps。
/// </summary>
public sealed class BuildManifestTrimTests : IDisposable
{
    private readonly string _outDir = Path.Combine(Path.GetTempPath(), "appfw-trim", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_outDir)) Directory.Delete(_outDir, recursive: true);
        }
        catch
        {
            // 临时目录清理尽力而为
        }
    }

    [Theory]
    [InlineData("torque")]
    [InlineData("hipot")]
    [InlineData("servopress")]
    [InlineData("motor")]
    public void Trim_SingleFamilyPackage_KeepsOnlyThatFamily(string branch)
    {
        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Trim(branch)));

        JsonElement families = doc.RootElement.GetProperty("families");
        Assert.Equal(1, families.GetArrayLength());
        Assert.Equal(branch, families[0].GetProperty("id").GetString());

        // 裁剪只允许动 families：组件与步骤缺失会让安装器变哑巴
        Assert.True(doc.RootElement.GetProperty("components").GetArrayLength() > 0);
        Assert.True(doc.RootElement.GetProperty("steps").GetArrayLength() > 0);
    }

    [Fact]
    public void Trim_FullPackage_KeepsAllFamilies()
    {
        int sourceCount;
        using (JsonDocument source = JsonDocument.Parse(File.ReadAllText(SourceManifestPath())))
            sourceCount = source.RootElement.GetProperty("families").GetArrayLength();

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Trim("full")));
        string[] ids = doc.RootElement.GetProperty("families").EnumerateArray()
            .Select(f => f.GetProperty("id").GetString() ?? string.Empty).ToArray();

        Assert.Equal(sourceCount, ids.Length);
        Assert.Contains("torque", ids);
        Assert.Contains("hipot", ids);
        Assert.Contains("full", ids);
    }

    [Fact]
    public void Trim_LegacyDefaultAlias_MapsToFull()
    {
        int sourceCount;
        using (JsonDocument source = JsonDocument.Parse(File.ReadAllText(SourceManifestPath())))
            sourceCount = source.RootElement.GetProperty("families").GetArrayLength();

        using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(Trim("default")));

        string[] ids = doc.RootElement.GetProperty("families").EnumerateArray()
            .Select(f => f.GetProperty("id").GetString() ?? string.Empty).ToArray();

        // default 是 full 的旧别名：家族集合必须与清单源完全一致。
        // 不写死数量——新增家族（如 servopress）时此处零维护，写死反而会误报裁剪失效。
        Assert.Equal(sourceCount, ids.Length);
        Assert.Contains("full", ids);
        Assert.Contains("servopress", ids);
    }

    [Fact]
    public void Trim_UnknownBranch_FailsWithoutOutput()
    {
        string output = Path.Combine(_outDir, "bad.json");
        (int exitCode, _, string stdErr) = RunTrim("kylin", output);

        Assert.NotEqual(0, exitCode);
        Assert.False(File.Exists(output), "未知分支必须失败且不得产出清单，防止坏包流入现场");
        Assert.Contains("kylin", stdErr, StringComparison.OrdinalIgnoreCase);
    }

    // ===== 辅助 =====

    private string Trim(string branch) => TrimWithScript(branch);

    private string TrimWithScript(string branch)
    {
        string output = Path.Combine(_outDir, $"components.{branch}.json");
        (int exitCode, string stdOut, string stdErr) = RunTrim(branch, output);
        Assert.True(exitCode == 0, $"trim-manifest.ps1 失败（branch={branch}, exit={exitCode}）：{stdErr}{stdOut}");
        Assert.True(File.Exists(output));
        return output;
    }

    private static (int ExitCode, string StdOut, string StdErr) RunTrim(string branch, string output)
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
                     "-ManifestPath", SourceManifestPath(),
                     "-Branch", branch,
                     "-OutputPath", output,
                 })
        {
            psi.ArgumentList.Add(arg);
        }

        using Process process = Process.Start(psi) ?? throw new InvalidOperationException("无法启动 powershell 进程");
        Task<string> stdout = process.StandardOutput.ReadToEndAsync();
        Task<string> stderr = process.StandardError.ReadToEndAsync();
        Assert.True(process.WaitForExit(120_000), "trim-manifest.ps1 超时（120s）");
        return (process.ExitCode, stdout.GetAwaiter().GetResult(), stderr.GetAwaiter().GetResult());
    }

    /// <summary>仓库根：从测试输出目录向上查找（bin\Debug\net10.0-… → …\client → 根）。</summary>
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "client", "installer", "scripts", "components.manifest.json")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException($"未能从 {AppContext.BaseDirectory} 向上定位仓库根（client\\installer\\scripts\\components.manifest.json）");
    }

    private static string ScriptPath() => Path.Combine(RepoRoot(), "client", "installer", "scripts", "trim-manifest.ps1");

    private static string SourceManifestPath() => Path.Combine(RepoRoot(), "client", "installer", "scripts", "components.manifest.json");
}
