using System.IO;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.LogHelper.Query;

namespace AppFramework.Client.Tests.Logging;

/// <summary>
/// 历史日志读取器（<see cref="LogArchiveReader"/>）行为契约：按月目录裁剪、时间/级别/分类/关键词
/// 过滤、命中上限截断、取消响应。断言全部基于临时目录里手写的日志文件，
/// 不依赖真实日志目录，也不依赖当前系统时间。
/// </summary>
public sealed class LogArchiveReaderTests : IDisposable
{
    private readonly string _root;

    public LogArchiveReaderTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "afw-logquery-" + Guid.NewGuid().ToString("N"));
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
            // 临时目录清理失败不影响断言结论
        }
    }

    /// <summary>写入 <c>{root}\{yyyy}\{MM}\Log{yyyyMMdd}.txt</c></summary>
    private void WriteLogFile(DateTime day, string fileName, params string[] lines)
    {
        string directory = Path.Combine(_root, day.ToString("yyyy"), day.ToString("MM"));
        Directory.CreateDirectory(directory);
        File.WriteAllLines(Path.Combine(directory, fileName), lines);
    }

    private static string Log(string time, string level, string source, LogCategory category, string message)
        => $"2026-10-{time} [T:5] [{source}] [{category}] {level} - {message}";

    /// <summary>区间外的条目不得出现在结果里，区间覆盖的文件都要扫</summary>
    [Fact]
    public async Task Query_TimeRange_ReturnsOnlyEntriesInsideWindow()
    {
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001.txt",
            Log("01 08:00:00,000", "INF", "Sys", LogCategory.System, "早于区间"),
            Log("01 09:00:00,000", "INF", "Sys", LogCategory.System, "区间内一"),
            Log("01 10:00:00,000", "WRN", "Sys", LogCategory.System, "区间内二"));

        LogArchiveReader reader = new(_root);
        LogQueryResult result = await reader.QueryAsync(new LogQueryFilter
        {
            Start = new DateTime(2026, 10, 1, 8, 30, 0),
            End = new DateTime(2026, 10, 1, 9, 30, 0)
        });

        Assert.Equal(["区间内一"], result.Entries.Select(static e => e.Message).ToArray());
        Assert.Equal(1, result.FilesScanned);
        Assert.Equal(3, result.TotalScanned);
        Assert.False(result.Truncated);
    }

    /// <summary>只枚举时间区间覆盖的月份目录：区间外的月不打开</summary>
    [Fact]
    public async Task Query_OutsideMonths_AreNotScanned()
    {
        WriteLogFile(new DateTime(2026, 9, 30), "Log20260930.txt",
            Log("01 09:00:00,000", "INF", "Sys", LogCategory.System, "九月"));
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001.txt",
            "2026-10-01 09:00:00,000 [T:5] [Sys] [System] INF - 十月");
        WriteLogFile(new DateTime(2026, 11, 1), "Log20261101.txt",
            "2026-11-01 09:00:00,000 [T:5] [Sys] [System] INF - 十一月");

        LogArchiveReader reader = new(_root);
        LogQueryResult result = await reader.QueryAsync(new LogQueryFilter
        {
            Start = new DateTime(2026, 10, 1),
            End = new DateTime(2026, 10, 31, 23, 59, 59)
        });

        Assert.Equal(1, result.FilesScanned);
        Assert.Equal(["十月"], result.Entries.Select(static e => e.Message).ToArray());
    }

    /// <summary>同一月份内多个文件（含滚动分卷）按文件名升序依次扫描</summary>
    [Fact]
    public async Task Query_MultipleFilesInMonth_AreScannedInNameOrder()
    {
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001.txt",
            "2026-10-01 09:00:00,000 [T:5] [Sys] [System] INF - 一");
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001_001.txt",
            "2026-10-01 09:00:01,000 [T:5] [Sys] [System] INF - 二");

        LogArchiveReader reader = new(_root);
        LogQueryResult result = await reader.QueryAsync(new LogQueryFilter
        {
            Start = new DateTime(2026, 10, 1),
            End = new DateTime(2026, 10, 2)
        });

        Assert.Equal(2, result.FilesScanned);
        Assert.Equal(["一", "二"], result.Entries.Select(static e => e.Message).ToArray());
    }

    /// <summary>级别与分类同时过滤，并统计命中里的错误 / 警告条数</summary>
    [Fact]
    public async Task Query_LevelAndCategoryFilters_AndCounters()
    {
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001.txt",
            Log("01 09:00:00,000", "INF", "Upload", LogCategory.External, "上传成功"),
            Log("01 09:00:01,000", "WRN", "Upload", LogCategory.External, "上传失败"),
            Log("01 09:00:02,000", "ERR", "Http", LogCategory.External, "传输失败"),
            Log("01 09:00:03,000", "ERR", "Config", LogCategory.Config, "配置写入失败"));

        LogArchiveReader reader = new(_root);
        LogQueryResult result = await reader.QueryAsync(new LogQueryFilter
        {
            Start = new DateTime(2026, 10, 1),
            End = new DateTime(2026, 10, 2),
            Categories = [LogCategory.External],
            Levels = [LogLevel.Warning, LogLevel.Error]
        });

        Assert.Equal(2, result.Entries.Count);
        Assert.Equal(1, result.ErrorCount);
        Assert.Equal(1, result.WarningCount);
    }

    /// <summary>关键词匹配内容、来源与异常续行文本，且不区分大小写</summary>
    [Fact]
    public async Task Query_Keyword_MatchesMessageSourceAndContinuation()
    {
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001.txt",
            Log("01 09:00:00,000", "INF", "Sys", LogCategory.System, "打开页面：HomeMenuItem"),
            Log("01 09:00:01,000", "ERR", "Upload", LogCategory.External, "上传中断"),
            "System.TimeoutException: TIMEOUT-AFTER-30S",
            Log("01 09:00:02,000", "INF", "Other", LogCategory.System, "无关内容"));

        LogArchiveReader reader = new(_root);

        LogQueryResult bySource = await reader.QueryAsync(new LogQueryFilter
        {
            Start = new DateTime(2026, 10, 1),
            End = new DateTime(2026, 10, 2),
            Keyword = "upload"
        });
        Assert.Equal(["上传中断"], bySource.Entries.Select(static e => e.Message).ToArray());
        Assert.Contains("TIMEOUT-AFTER-30S", bySource.Entries[0].ExceptionText);

        LogQueryResult byContinuation = await reader.QueryAsync(new LogQueryFilter
        {
            Start = new DateTime(2026, 10, 1),
            End = new DateTime(2026, 10, 2),
            Keyword = "timeout-after-30s"
        });
        Assert.Equal(["上传中断"], byContinuation.Entries.Select(static e => e.Message).ToArray());
    }

    /// <summary>命中上限即停并置 Truncated（避免一次拉满整个历史目录）</summary>
    [Fact]
    public async Task Query_MaxEntries_StopsAndFlagsTruncated()
    {
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001.txt",
            Log("01 09:00:00,000", "INF", "Sys", LogCategory.System, "一"),
            Log("01 09:00:01,000", "INF", "Sys", LogCategory.System, "二"),
            Log("01 09:00:02,000", "INF", "Sys", LogCategory.System, "三"));

        LogArchiveReader reader = new(_root);
        LogQueryResult result = await reader.QueryAsync(new LogQueryFilter
        {
            Start = new DateTime(2026, 10, 1),
            End = new DateTime(2026, 10, 2),
            MaxEntries = 2
        });

        Assert.True(result.Truncated);
        Assert.Equal(2, result.Entries.Count);
    }

    /// <summary>已取消的查询必须立刻抛出，不能先扫文件</summary>
    [Fact]
    public async Task Query_Cancelled_Throws()
    {
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001.txt",
            Log("01 09:00:00,000", "INF", "Sys", LogCategory.System, "一"));

        LogArchiveReader reader = new(_root);
        using CancellationTokenSource cts = new();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reader.QueryAsync(
            new LogQueryFilter { Start = new DateTime(2026, 10, 1), End = new DateTime(2026, 10, 2) },
            cts.Token));
    }

    /// <summary>目录不存在时返回空结果而不是抛异常</summary>
    [Fact]
    public async Task Query_MissingDirectory_ReturnsEmpty()
    {
        LogArchiveReader reader = new(Path.Combine(_root, "not-exist"));

        LogQueryResult result = await reader.QueryAsync(new LogQueryFilter());

        Assert.Empty(result.Entries);
        Assert.Equal(0, result.FilesScanned);
        Assert.False(result.Truncated);
    }

    /// <summary>脏行不得中断整份文件的解析：它只作为上一条的续行或直接忽略</summary>
    [Fact]
    public async Task Query_DirtyLines_DoNotBreakScan()
    {
        WriteLogFile(new DateTime(2026, 10, 1), "Log20261001.txt",
            "文件开头的一行说明",
            Log("01 09:00:00,000", "INF", "Sys", LogCategory.System, "正常一"),
            "  at Some.Stack.Frame()",
            Log("01 09:00:01,000", "INF", "Sys", LogCategory.System, "正常二"));

        LogArchiveReader reader = new(_root);
        LogQueryResult result = await reader.QueryAsync(new LogQueryFilter
        {
            Start = new DateTime(2026, 10, 1),
            End = new DateTime(2026, 10, 2)
        });

        Assert.Equal(["正常一", "正常二"], result.Entries.Select(static e => e.Message).ToArray());
        Assert.Contains("at Some.Stack.Frame()", result.Entries[0].ExceptionText);
        Assert.False(result.Entries[1].HasException);
    }
}
