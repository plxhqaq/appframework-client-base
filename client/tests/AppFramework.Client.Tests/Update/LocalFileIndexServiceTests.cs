using System.Security.Cryptography;
using System.Text;
using AppFramework.Communication.Server;
using AppFramework.Server.Shared.Contracts;

namespace AppFramework.Client.Tests.Update;

/// <summary>
/// 本地文件索引差异计算测试（方案 §六：客户端单测）。覆盖 content-addressed 比对：
/// 全匹配（差异为空）、缺失、变更（哈希不符）、多余文件（本地有目标无）→ 删除候选，
/// 以及 Data/Temp/Updater 受保护目录既不进删除候选也不进下载候选（守护持久数据与运行中的更新器），
/// 另有暂存清单只含差异条目。缓存路径注入临时目录以隔离。
/// </summary>
public sealed class LocalFileIndexServiceTests : IDisposable
{
    private readonly string _root;
    private readonly string _appRoot;
    private readonly string _cachePath;

    public LocalFileIndexServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "af-index-" + Guid.NewGuid().ToString("N"));
        _appRoot = Path.Combine(_root, "app");
        Directory.CreateDirectory(_appRoot);
        _cachePath = Path.Combine(_root, "update-index.json");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static string Sha(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private void Write(string relative, string content)
    {
        string p = Path.Combine(_appRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, content);
    }

    private static UpdateManifestDto Manifest(params (string path, string content)[] files)
    {
        var entries = new List<UpdateManifestEntry>();
        foreach ((string path, string content) in files)
        {
            entries.Add(new UpdateManifestEntry(path, Sha(content), Encoding.UTF8.GetByteCount(content)));
        }
        return new UpdateManifestDto(1, "full", "1.0.0.1", null, DateTimeOffset.UtcNow, entries.ToArray());
    }

    private LocalFileIndexService NewIndex() => new(_appRoot, _cachePath);

    [Fact]
    public void AllMatch_DiffIsEmpty()
    {
        Write("a.txt", "AAA");
        Write("sub/b.dll", "BBB");
        UpdateManifestDto m = Manifest(("a.txt", "AAA"), ("sub/b.dll", "BBB"));

        UpdateDiff diff = NewIndex().ComputeDiff(m);

        Assert.True(diff.IsEmpty);
    }

    [Fact]
    public void MissingAndChanged_AreDownloadEntries()
    {
        Write("a.txt", "OLD"); // 内容变 → 需下载
        UpdateManifestDto m = Manifest(("a.txt", "NEW"), ("absent.txt", "XYZ"));

        UpdateDiff diff = NewIndex().ComputeDiff(m);

        Assert.Equal(2, diff.DownloadEntries.Count);
        Assert.Contains(diff.DownloadEntries, e => e.Path == "absent.txt");
        Assert.Contains(diff.DownloadEntries, e => e.Path == "a.txt");
    }

    [Fact]
    public void ExtraAppFile_BecomesDeleteCandidate()
    {
        Write("a.txt", "AAA");
        Write("obsolete.dll", "GONE"); // 本地有、目标无 → 删除候选
        UpdateManifestDto m = Manifest(("a.txt", "AAA"));

        UpdateDiff diff = NewIndex().ComputeDiff(m);

        Assert.Contains("obsolete.dll", diff.DeleteRelativePaths);
        Assert.Empty(diff.DownloadEntries);
    }

    [Fact]
    public void ProtectedDirectories_NeverEnterDeleteCandidates()
    {
        Write("a.txt", "AAA");
        Write("Data/user.db", "KEEP");
        Write("Temp/cache.tmp", "KEEP");
        Write("Updater/AppFramework.Updater.exe", "KEEP");
        UpdateManifestDto m = Manifest(("a.txt", "AAA"));

        UpdateDiff diff = NewIndex().ComputeDiff(m);

        Assert.DoesNotContain(diff.DeleteRelativePaths, p => p.StartsWith("Data/", StringComparison.Ordinal));
        Assert.DoesNotContain(diff.DeleteRelativePaths, p => p.StartsWith("Temp/", StringComparison.Ordinal));
        Assert.DoesNotContain(diff.DeleteRelativePaths, p => p.StartsWith("Updater/", StringComparison.Ordinal));
    }

    [Fact]
    public void UpdaterEntriesInManifest_NeverEnterDownloadEntries()
    {
        // 包清单会把 Updater/AppFramework.Updater.exe 也算进来（它与已装版本哈希不同）。
        // 若跟着下载，换文件阶段更新器会去替换正在运行的自己 → 必然失败回滚。
        Write("a.txt", "OLD");
        Write("Updater/AppFramework.Updater.exe", "RUNNING");
        UpdateManifestDto m = Manifest(("a.txt", "NEW"), ("Updater/AppFramework.Updater.exe", "NEWSELF"));

        UpdateDiff diff = NewIndex().ComputeDiff(m);

        Assert.Equal(["a.txt"], diff.DownloadEntries.Select(e => e.Path));
    }

    [Fact]
    public void BuildStagedManifest_KeepsOnlyDiffEntries()
    {
        // 更新器契约里的 manifest 描述“暂存中待落地的文件集”，写成全量清单会让预校验报“暂存缺文件”。
        Write("a.txt", "OLD");
        Write("same.dll", "SAME");
        UpdateManifestDto m = Manifest(("a.txt", "NEW"), ("same.dll", "SAME"), ("absent.txt", "XYZ"));

        UpdateDiff diff = NewIndex().ComputeDiff(m);
        UpdateManifestDto staged = diff.BuildStagedManifest(m);

        Assert.Equal(2, staged.Entries.Length);
        Assert.DoesNotContain(staged.Entries, e => e.Path == "same.dll");
        // 元信息随差异清单保留（更新器据此取 version/branch）
        Assert.Equal(m.Version, staged.Version);
        Assert.Equal(m.Branch, staged.Branch);
        Assert.Equal(m.SchemaVersion, staged.SchemaVersion);
    }

    [Fact]
    public void InstallerSidecarFiles_NeverEnterDeleteCandidates()
    {
        // 回归：安装器写的顶层侧载不在发布载荷清单里，旧逻辑会当“本地有/目标无”的旧文件删掉，
        // 导致产品身份从 {family}-lic 回退成 {family}，授权版被就地降级成非授权外观。
        Write("a.txt", "AAA");
        Write("VersionBranch.json", "lic-identity");
        Write("DataLocations.json", "{}");
        Write("installed-manifest.json", "{}");
        Write("obsolete.dll", "GONE"); // 普通旧文件仍应被删
        UpdateManifestDto m = Manifest(("a.txt", "AAA"));

        UpdateDiff diff = NewIndex().ComputeDiff(m);

        Assert.DoesNotContain("VersionBranch.json", diff.DeleteRelativePaths);
        Assert.DoesNotContain("DataLocations.json", diff.DeleteRelativePaths);
        Assert.DoesNotContain("installed-manifest.json", diff.DeleteRelativePaths);
        Assert.Contains("obsolete.dll", diff.DeleteRelativePaths);
    }

    [Fact]
    public void InstallerManagedAdbDirectory_NeverEnterDeleteCandidates()
    {
        // 回归：安装器把 platform-tools.zip 解压摊平到 {app}\adb（不在发布载荷清单里）。
        // 旧逻辑会把整个 adb 目录当“本地有/目标无”的旧文件写进删除清单，增量更新后 adb 被删、设备失联。
        Write("a.txt", "AAA");
        Write("adb/adb.exe", "ADB");
        Write("adb/AdbWinApi.dll", "DLL");
        UpdateManifestDto m = Manifest(("a.txt", "AAA"));

        UpdateDiff diff = NewIndex().ComputeDiff(m);

        Assert.DoesNotContain(diff.DeleteRelativePaths, p => p.StartsWith("adb/", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void EmptyManifest_ProducesNoDeletes()
    {
        Write("a.txt", "AAA");
        var m = new UpdateManifestDto(1, "full", "1.0.0.1", null, DateTimeOffset.UtcNow, []);

        UpdateDiff diff = NewIndex().ComputeDiff(m);

        // 保守：空清单绝不面积删除
        Assert.Empty(diff.DeleteRelativePaths);
    }
}
