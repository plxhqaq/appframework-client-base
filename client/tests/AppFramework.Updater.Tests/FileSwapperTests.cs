using System.Security.Cryptography;
using System.Text;
using AppFramework.Updater.Engine;

namespace AppFramework.Updater.Tests;

/// <summary>
/// 换文件事务与路径防护测试（方案 §六：更新器单测）。覆盖：
/// 清单预校验（缺文件/哈希不符/未变文件不必在暂存）、原子替换成功、落地校验失败回滚、
/// 删除项软删、安装器侧载与 adb 目录拒绝删除、更新器自身目录不自替换、路径穿越拒绝、哈希判定。
/// 全部走临时目录，纯文件系统逻辑，不启动真实进程。
/// </summary>
public sealed class FileSwapperTests : IDisposable
{
    private readonly string _root;

    public FileSwapperTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "af-updater-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // 临时清理，尽力而为
        }
    }

    private string Dir(string name)
    {
        string p = Path.Combine(_root, name);
        Directory.CreateDirectory(p);
        return p;
    }

    private static string Sha(string content) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
    }

    private static UpdateFileEntry Entry(string path, string content) => new(path, Sha(content), content.Length);

    private static UpdateLogger Logger() => UpdateLogger.Create(null);

    [Fact]
    public void Preverify_AllStagedMatch_Succeeds()
    {
        string staged = Dir("staged");
        string target = Dir("target");
        Write(Path.Combine(staged, "a.txt"), "AAA");
        Write(Path.Combine(staged, "sub/b.dll"), "BBB");
        var manifest = new UpdateManifestInfo("full", "1.0.0.1",
            [Entry("a.txt", "AAA"), Entry("sub/b.dll", "BBB")]);

        SwapOutcome r = FileSwapper.Preverify(manifest, target, staged);

        Assert.True(r.Success);
    }

    [Fact]
    public void Preverify_UnchangedFileAbsentFromStaged_Succeeds()
    {
        // 增量更新的常态：客户端只下差异文件，本地已是要望内容的文件不会进暂存。
        // 预校验若按“暂存必须有”判死，每次增量都会整体失败（现场 bug）。
        string staged = Dir("staged-unchanged");
        string target = Dir("target-unchanged");
        Write(Path.Combine(staged, "a.txt"), "NEW");
        Write(Path.Combine(target, "a.txt"), "OLD");
        Write(Path.Combine(target, "same.dll"), "SAME");
        var manifest = new UpdateManifestInfo("full", "1.0.0.2",
            [Entry("a.txt", "NEW"), Entry("same.dll", "SAME")]);

        SwapOutcome r = FileSwapper.Preverify(manifest, target, staged);

        Assert.True(r.Success);
    }

    [Fact]
    public void Preverify_UpdaterEntryIsIgnored()
    {
        // 包清单里有 Updater/ 条目，但它既不在暂存、装的也不是新版本内容：
        // 更新器正从该目录运行，不能要求它被本次增量换掉。
        string staged = Dir("staged-self");
        string target = Dir("target-self");
        Write(Path.Combine(staged, "a.txt"), "NEW");
        Write(Path.Combine(target, "Updater/AppFramework.Updater.exe"), "RUNNING");
        var manifest = new UpdateManifestInfo("full", "1.0.0.2",
            [Entry("a.txt", "NEW"), Entry("Updater/AppFramework.Updater.exe", "NEWSELF")]);

        SwapOutcome r = FileSwapper.Preverify(manifest, target, staged);

        Assert.True(r.Success);
    }

    [Fact]
    public void Preverify_MissingStagedFile_Fails()
    {
        string staged = Dir("staged2");
        string target = Dir("target2");
        Write(Path.Combine(staged, "a.txt"), "AAA");
        var manifest = new UpdateManifestInfo("full", "1.0.0.1",
            [Entry("a.txt", "AAA"), Entry("gone.txt", "XXX")]);

        SwapOutcome r = FileSwapper.Preverify(manifest, target, staged);

        Assert.False(r.Success);
        Assert.Contains("暂存缺文件", r.Message);
    }

    [Fact]
    public void Preverify_HashMismatch_Fails()
    {
        string staged = Dir("staged3");
        string target = Dir("target3");
        Write(Path.Combine(staged, "a.txt"), "AAA");
        var manifest = new UpdateManifestInfo("full", "1.0.0.1",
            [new UpdateFileEntry("a.txt", Sha("DIFFERENT"), 3)]);

        SwapOutcome r = FileSwapper.Preverify(manifest, target, staged);

        Assert.False(r.Success);
        Assert.Contains("校验不符", r.Message);
    }

    [Fact]
    public void Apply_ReplacesAndDeletes_CommitsOnSuccess()
    {
        string staged = Dir("ok-staged");
        string target = Dir("ok-target");
        string rollback = Dir("ok-rollback");

        // 目标旧状态：a.txt=OLD，obsolete.txt 应被删
        Write(Path.Combine(target, "a.txt"), "OLD");
        Write(Path.Combine(target, "obsolete.txt"), "BYE");
        // 暂存新内容
        Write(Path.Combine(staged, "a.txt"), "NEW");

        var manifest = new UpdateManifestInfo("full", "1.0.0.2", [Entry("a.txt", "NEW")]);
        string[] deleteList = ["obsolete.txt"];

        SwapOutcome r;
        using (UpdateLogger log = Logger())
        {
            r = FileSwapper.Apply(manifest, deleteList, staged, target, rollback, log);
        }

        Assert.True(r.Success);
        Assert.Equal("NEW", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.False(File.Exists(Path.Combine(target, "obsolete.txt")));
        // 提交后回滚目录被清理
        Assert.False(Directory.Exists(rollback));
    }

    [Fact]
    public void Apply_ProtectedSidecarInDeleteList_IsNotDeleted_Succeeds()
    {
        // 旧客户端会把“本地有/目标无”的安装器顶层侧载（产品身份等）误写进删除清单。
        // 更新器必须拒绝删它们，否则产品身份丢 -lic 回退成家族，授权版被就地降级；
        // 且不能因“删除项仍存在”而回滚整次更新。
        string staged = Dir("sc-staged");
        string target = Dir("sc-target");
        string rollback = Dir("sc-rollback");

        Write(Path.Combine(target, "a.txt"), "OLD");
        Write(Path.Combine(target, "VersionBranch.json"), "lic-identity");
        Write(Path.Combine(target, "DataLocations.json"), "db-path");
        Write(Path.Combine(staged, "a.txt"), "NEW");

        var manifest = new UpdateManifestInfo("full", "1.0.0.2", [Entry("a.txt", "NEW")]);
        string[] deleteList = ["VersionBranch.json", "DataLocations.json"];

        SwapOutcome r;
        using (UpdateLogger log = Logger())
        {
            r = FileSwapper.Apply(manifest, deleteList, staged, target, rollback, log);
        }

        Assert.True(r.Success);
        Assert.False(r.RolledBack);
        Assert.Equal("NEW", File.ReadAllText(Path.Combine(target, "a.txt")));
        // 侧载原状保留
        Assert.Equal("lic-identity", File.ReadAllText(Path.Combine(target, "VersionBranch.json")));
        Assert.Equal("db-path", File.ReadAllText(Path.Combine(target, "DataLocations.json")));
        Assert.False(Directory.Exists(rollback));
    }

    [Fact]
    public void Apply_InstallerManagedAdbInDeleteList_IsNotDeleted_Succeeds()
    {
        // 回归：旧客户端会把 {app}\adb（安装器解压的 platform-tools，不在发布清单）误写进删除清单。
        // 更新器必须拒绝删它，且不能因“删除项仍存在”而回滚整次更新（现场：增量更新后 adb 消失）。
        string staged = Dir("adb-staged");
        string target = Dir("adb-target");
        string rollback = Dir("adb-rollback");

        Write(Path.Combine(target, "a.txt"), "OLD");
        Write(Path.Combine(target, "adb/adb.exe"), "ADB");
        Write(Path.Combine(staged, "a.txt"), "NEW");

        var manifest = new UpdateManifestInfo("full", "1.0.0.2", [Entry("a.txt", "NEW")]);
        string[] deleteList = ["adb/adb.exe"];

        SwapOutcome r;
        using (UpdateLogger log = Logger())
        {
            r = FileSwapper.Apply(manifest, deleteList, staged, target, rollback, log);
        }

        Assert.True(r.Success);
        Assert.False(r.RolledBack);
        Assert.Equal("NEW", File.ReadAllText(Path.Combine(target, "a.txt")));
        Assert.Equal("ADB", File.ReadAllText(Path.Combine(target, "adb/adb.exe")));
        Assert.False(Directory.Exists(rollback));
    }

    [Fact]
    public void Apply_SkipsUpdaterEntries_SwapsRest()
    {
        // 清单含更新器自身条目且暂存里根本没有它：若不去跳过，备份阶段会移动运行中的自己而失败回滚。
        string staged = Dir("self-staged");
        string target = Dir("self-target");
        string rollback = Dir("self-rollback");

        Write(Path.Combine(target, "a.txt"), "OLD");
        Write(Path.Combine(target, "Updater/AppFramework.Updater.exe"), "RUNNING");
        Write(Path.Combine(staged, "a.txt"), "NEW");

        var manifest = new UpdateManifestInfo("full", "1.0.0.2",
            [Entry("a.txt", "NEW"), Entry("Updater/AppFramework.Updater.exe", "NEWSELF")]);

        SwapOutcome r;
        using (UpdateLogger log = Logger())
        {
            r = FileSwapper.Apply(manifest, [], staged, target, rollback, log);
        }

        Assert.True(r.Success);
        Assert.Equal("NEW", File.ReadAllText(Path.Combine(target, "a.txt")));
        // 更新器 exe 原状不动（由更新器分发通道负责升级）
        Assert.Equal("RUNNING", File.ReadAllText(Path.Combine(target, "Updater/AppFramework.Updater.exe")));
        Assert.False(Directory.Exists(rollback));
    }

    [Fact]
    public void Apply_PostVerificationFails_RollsBackToOriginal()
    {
        string staged = Dir("rb-staged");
        string target = Dir("rb-target");
        string rollback = Dir("rb-rollback");

        Write(Path.Combine(target, "a.txt"), "OLD");
        // 暂存内容与清单期望哈希不符 → 换文件后落地校验失败
        Write(Path.Combine(staged, "a.txt"), "CORRUPT");
        var manifest = new UpdateManifestInfo("full", "1.0.0.3",
            [new UpdateFileEntry("a.txt", Sha("EXPECTED_BUT_ABSENT"), 7)]);

        SwapOutcome r;
        using (UpdateLogger log = Logger())
        {
            r = FileSwapper.Apply(manifest, [], staged, target, rollback, log);
        }

        Assert.False(r.Success);
        Assert.True(r.RolledBack);
        // 原状恢复：a.txt 仍是 OLD，不留坏状态
        Assert.Equal("OLD", File.ReadAllText(Path.Combine(target, "a.txt")));
    }

    [Fact]
    public void CombineSafe_ValidSubPath_ResolvesInsideBase()
    {
        string baseDir = Dir("guard");
        string result = PathGuard.CombineSafe(baseDir, "sub/a.dll");
        Assert.StartsWith(Path.GetFullPath(baseDir), result, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith("a.dll", result);
    }

    [Theory]
    [InlineData("../evil")]
    [InlineData("sub/../../evil")]
    [InlineData("/etc/passwd")]
    [InlineData("C:\\Windows\\evil.dll")]
    public void CombineSafe_TraversalInputs_Throw(string bad)
    {
        string baseDir = Dir("guard2");
        Assert.Throws<InvalidOperationException>(() => PathGuard.CombineSafe(baseDir, bad));
    }

    [Fact]
    public void MatchesFile_CorrectAndWrongHash()
    {
        string d = Dir("hash");
        string f = Path.Combine(d, "x.txt");
        Write(f, "HELLO");

        Assert.True(HashUtil.MatchesFile(f, Sha("HELLO")));
        Assert.True(HashUtil.MatchesFile(f, Sha("HELLO").ToUpperInvariant()));
        Assert.False(HashUtil.MatchesFile(f, Sha("NOPE")));
        Assert.False(HashUtil.MatchesFile(Path.Combine(d, "missing.txt"), Sha("HELLO")));
    }
}
