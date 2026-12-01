using AppFramework.Hardware;

namespace AppFramework.Client.Tests.Hardware;

/// <summary>
/// <see cref="AdbExecutableLocator.GetCandidates"/> 的候选顺序契约：先看应用根目录
/// （内置 adb 子目录、根目录 adb.exe），再看安装根目录的上一层（adb.exe、adb\adb.exe）。
/// 便携部署常把 adb 放在应用目录上一级，扩大候选范围后必须保持该优先级。
/// 仅拼路径，不探测进程、不依赖设备。
/// </summary>
public sealed class AdbExecutableLocatorTests
{
    [Fact]
    public void GetCandidates_StartsWithAppRootAndParentDirectory()
    {
        string baseDirectory = AppContext.BaseDirectory;
        string expectedRootAdb = Path.GetFullPath(Path.Combine(baseDirectory, "adb", "adb.exe"));
        string expectedRootExe = Path.GetFullPath(Path.Combine(baseDirectory, "adb.exe"));
        string? parent = Directory.GetParent(
            baseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))?.FullName;

        IReadOnlyList<string> candidates = AdbExecutableLocator.GetCandidates();

        Assert.True(candidates.Count >= (parent is null ? 2 : 4));
        Assert.Equal(expectedRootAdb, candidates[0]);
        Assert.Equal(expectedRootExe, candidates[1]);

        if (parent is not null)
        {
            Assert.Equal(Path.Combine(parent, "adb.exe"), candidates[2]);
            Assert.Equal(Path.Combine(parent, "adb", "adb.exe"), candidates[3]);
        }
    }
}
