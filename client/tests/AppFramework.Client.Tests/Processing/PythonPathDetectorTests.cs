using AppFramework.Data.Processing.Tools.Python;

namespace AppFramework.Client.Tests.Processing;

/// <summary>
/// <see cref="PythonPathDetector"/> 的候选筛选与可用性判定。
///
/// 为什么值得测：启动自检（App 启动时路径为空则探测一次并回写）与设置页「自动检测」共用本类，
/// 一旦筛选口径写错（空白候选当成命中、校验异常直接外抛），表现为「路径被写成空/启动日志刷异常」，
/// 现场只会看到 Python 算子失效而不易定位。故此处锁定：首个通过者即命中、空白与异常候选跳过、
/// 全不通过返回 null、<see cref="PythonPathDetector.IsUsable"/> 只看文件存在与否。
/// 不调用 <see cref="PythonPathDetector.Detect"/>（要起子进程探活，且结果依赖机器环境）。
/// </summary>
public sealed class PythonPathDetectorTests
{
    [Fact]
    public void PickFirstValid_FirstAccepted_ReturnsIt()
    {
        List<string> candidates = [@"C:\a\python.exe", @"C:\b\python.exe"];

        string? hit = PythonPathDetector.PickFirstValid(candidates, c => c.EndsWith(@"\a\python.exe", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(@"C:\a\python.exe", hit);
    }

    [Fact]
    public void PickFirstValid_SkipsBlankAndThrowingValidator()
    {
        List<string> candidates = ["", "   ", @"C:\boom\python.exe", @"C:\ok\python.exe"];

        string? hit = PythonPathDetector.PickFirstValid(candidates, c =>
            c.Contains("boom", StringComparison.OrdinalIgnoreCase)
                ? throw new InvalidOperationException("探活异常应视为不通过")
                : c.Contains("ok", StringComparison.OrdinalIgnoreCase));

        Assert.Equal(@"C:\ok\python.exe", hit);
    }

    [Fact]
    public void PickFirstValid_NoMatch_ReturnsNull()
    {
        Assert.Null(PythonPathDetector.PickFirstValid([@"C:\a\python.exe"], _ => false));
    }

    [Fact]
    public void PickFirstValid_NullArguments_Throw()
    {
        Assert.Throws<ArgumentNullException>(() => PythonPathDetector.PickFirstValid(null!, _ => true));
        Assert.Throws<ArgumentNullException>(() => PythonPathDetector.PickFirstValid([], null!));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\definitely-not-exist\python.exe")]
    public void IsUsable_BlankOrMissing_ReturnsFalse(string? path)
    {
        Assert.False(PythonPathDetector.IsUsable(path));
    }

    [Fact]
    public void IsUsable_ExistingFile_ReturnsTrue()
    {
        string temp = Path.Combine(Path.GetTempPath(), $"python-probe-{Guid.NewGuid():N}.exe");
        try
        {
            File.WriteAllText(temp, string.Empty);
            Assert.True(PythonPathDetector.IsUsable(temp));
        }
        finally
        {
            // 探测用的临时文件不得残留
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }

    [Fact]
    public void IsValidExecutable_MissingFile_ReturnsFalse()
    {
        Assert.False(PythonPathDetector.IsValidExecutable(@"C:\definitely-not-exist\python.exe"));
    }
}
