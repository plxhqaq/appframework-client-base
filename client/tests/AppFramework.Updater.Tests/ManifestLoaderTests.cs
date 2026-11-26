using AppFramework.Updater.Engine;

namespace AppFramework.Updater.Tests;

/// <summary>
/// 清单/删除清单加载器测试（方案 §六）。校验 manifest.json 强类型镜像解析、空/损坏拒绝、
/// 删除清单缺省返回空数组（保守：绝不因缺文件大面积删）。
/// </summary>
public sealed class ManifestLoaderTests : IDisposable
{
    private readonly string _root;

    public ManifestLoaderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "af-manifest-tests-" + Guid.NewGuid().ToString("N"));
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
        }
    }

    [Fact]
    public void Load_ValidManifest_ParsesEntries()
    {
        string path = Path.Combine(_root, "manifest.json");
        File.WriteAllText(path, """
        {
          "schemaVersion": 1,
          "branch": "torque",
          "version": "1.2.3.45",
          "gitCommit": "abc1234",
          "generatedAt": "2026-01-02T03:04:05Z",
          "entries": [
            { "path": "AppFramework.exe", "sha256": "aa", "size": 100 },
            { "path": "sub/x.dll", "sha256": "bb", "size": 200 }
          ]
        }
        """);

        UpdateManifestInfo info = ManifestLoader.Load(path);

        Assert.Equal("torque", info.Branch);
        Assert.Equal("1.2.3.45", info.Version);
        Assert.Equal(2, info.Entries.Length);
        Assert.Equal("sub/x.dll", info.Entries[1].Path);
        Assert.Equal(200L, info.Entries[1].Size);
    }

    [Fact]
    public void Load_EmptyEntries_Throws()
    {
        string path = Path.Combine(_root, "empty.json");
        File.WriteAllText(path, """
        { "schemaVersion": 1, "branch": "full", "version": "1.0.0.1", "generatedAt": "2026-01-02T03:04:05Z", "entries": [] }
        """);

        Assert.Throws<InvalidOperationException>(() => ManifestLoader.Load(path));
    }

    [Fact]
    public void LoadDeleteList_MissingFile_ReturnsEmpty()
    {
        string[] list = ManifestLoader.LoadDeleteList(Path.Combine(_root, "nope.json"));
        Assert.Empty(list);
    }

    [Fact]
    public void LoadDeleteList_ValidArray_ReturnsPaths()
    {
        string path = Path.Combine(_root, "delete-list.json");
        File.WriteAllText(path, """["obsolete/a.dll", "b.txt"]""");

        string[] list = ManifestLoader.LoadDeleteList(path);

        Assert.Equal(2, list.Length);
        Assert.Equal("obsolete/a.dll", list[0]);
    }
}
