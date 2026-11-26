using AppFramework.Communication.Server;

namespace AppFramework.Client.Tests.Update;

/// <summary>
/// 增量差异下载的聚合进度测试（需求：百分比 = 整批已下字节 / 整批待下字节）。
/// 锁住回归点：旧口径把单文件进度直接透传，导致每个小文件都从 0% 跑到 100%（进度条来回跳动）。
/// </summary>
public sealed class CumulativeDownloadProgressTests
{
    /// <summary>收集转发结果的假进度（<see cref="Progress{T}"/> 会投 UI 线程，单测里不需要）。</summary>
    private sealed class Collector : IProgress<DownloadProgress>
    {
        public List<DownloadProgress> Reports { get; } = new();

        public void Report(DownloadProgress value) => Reports.Add(value);
    }

    [Fact]
    public void SecondFile_ContinuesFromFirstFileInsteadOfRestartingAtZero()
    {
        var collected = new Collector();
        var cumulative = new CumulativeDownloadProgress(collected, totalBytes: 200);

        cumulative.Report(new DownloadProgress(50, 100));   // 文件1 下到一半
        cumulative.AddCompleted(100);                        // 文件1 到手
        cumulative.Report(new DownloadProgress(10, 100));    // 文件2 刚起头

        Assert.Equal(2, collected.Reports.Count);
        Assert.Equal(50, collected.Reports[0].DownloadedBytes);
        Assert.Equal(200, collected.Reports[0].TotalBytes);
        // 关键断言：文件2 起头时整批已是 110/200（55%），而不是单文件的 10/100（10%）
        Assert.Equal(110, collected.Reports[1].DownloadedBytes);
        Assert.Equal(200, collected.Reports[1].TotalBytes);
        Assert.True(collected.Reports[1].Percent > collected.Reports[0].Percent);
    }

    [Fact]
    public void SkippedResumeFile_CountsIntoBaseSoProgressStartsAboveZero()
    {
        var collected = new Collector();
        var cumulative = new CumulativeDownloadProgress(collected, totalBytes: 300);

        cumulative.AddCompleted(100); // 续传跳过的已完成文件：字节直接计入基线
        cumulative.Report(new DownloadProgress(20, 200));

        Assert.Equal(120, Assert.Single(collected.Reports).DownloadedBytes);
    }

    [Fact]
    public void OversizedSingleFileReport_IsClampedToTotal()
    {
        var collected = new Collector();
        var cumulative = new CumulativeDownloadProgress(collected, totalBytes: 100);

        cumulative.AddCompleted(100);
        cumulative.Report(new DownloadProgress(100, 100)); // 基线已含该文件：不得报到 200/100

        DownloadProgress last = collected.Reports[^1];
        Assert.Equal(100, last.DownloadedBytes);
        Assert.Equal(100d, last.Percent);
    }

    [Fact]
    public void NegativeBytes_IgnoredInsteadOfPullingProgressBack()
    {
        var collected = new Collector();
        var cumulative = new CumulativeDownloadProgress(collected, totalBytes: 100);

        cumulative.AddCompleted(60);
        cumulative.AddCompleted(-10);
        cumulative.Report(new DownloadProgress(-5, 40));

        Assert.Equal(60, Assert.Single(collected.Reports).DownloadedBytes);
    }
}
