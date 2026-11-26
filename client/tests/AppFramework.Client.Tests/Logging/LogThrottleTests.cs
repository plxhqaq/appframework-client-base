using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.LogHelper.Service;

namespace AppFramework.Client.Tests.Logging;

/// <summary>
/// 日志节流（<see cref="LogThrottle"/>）契约：同一 key 在窗口内只落第一条，跨窗口落一条并带上
/// 被压掉的次数；不同 key 互不影响；并发调用不得重复写。
/// <para>
/// 节流是「周期性事件不刷屏」的唯一手段，判错的后果是现场丢日志或日志重新变成噪音，
/// 因此每个边界（窗口内 / 跨窗口 / 无 key / 并发）都单独钉一条断言。
/// </para>
/// </summary>
public sealed class LogThrottleTests : IDisposable
{
    private readonly CapturingLogger _capture = new();

    public LogThrottleTests()
    {
        LogThrottle.ResetForTests();
        AppLogger.Initialize(_capture);
    }

    public void Dispose() => _capture.Dispose();

    /// <summary>窗口内重复调用只落第一条</summary>
    [Fact]
    public void Info_SameKeyInsideWindow_WritesOnce()
    {
        const string key = "throttle-once";
        for (int i = 0; i < 5; i++)
        {
            LogThrottle.Info(LogCategory.Config, key, $"marker-once-{i}", TimeSpan.FromMinutes(5));
        }

        string[] written = _capture.Messages("marker-once").ToArray();
        Assert.Single(written);
        Assert.Equal("marker-once-0", written[0]);
    }

    /// <summary>跨窗口后落一条，并附上窗口内被压掉的次数</summary>
    [Fact]
    public void Info_NextWindow_ReportsSuppressedCount()
    {
        const string key = "throttle-window";
        TimeSpan window = TimeSpan.FromMilliseconds(80);

        LogThrottle.Info(LogCategory.Config, key, "marker-window-first", window);
        LogThrottle.Info(LogCategory.Config, key, "marker-window-suppressed", window);
        LogThrottle.Info(LogCategory.Config, key, "marker-window-suppressed", window);

        // 等过窗口后再打一次：这一条必须落，且带上被压掉的两条
        Thread.Sleep(150);
        LogThrottle.Info(LogCategory.Config, key, "marker-window-second", window);

        string[] written = _capture.Messages("marker-window").ToArray();
        Assert.Equal(2, written.Length);
        Assert.Equal("marker-window-first", written[0]);
        Assert.StartsWith("marker-window-second", written[1], StringComparison.Ordinal);
        Assert.Contains("另有 2 次", written[1]);
    }

    /// <summary>不同 key 互不影响（同一窗口内各自都能落一条）</summary>
    [Fact]
    public void DifferentKeys_AreIndependent()
    {
        LogThrottle.Info(LogCategory.Device, "key-a", "marker-a", TimeSpan.FromMinutes(5));
        LogThrottle.Info(LogCategory.Device, "key-b", "marker-b", TimeSpan.FromMinutes(5));
        LogThrottle.Info(LogCategory.Device, "key-a", "marker-a", TimeSpan.FromMinutes(5));

        Assert.Single(_capture.Messages("marker-a"));
        Assert.Single(_capture.Messages("marker-b"));
    }

    /// <summary>没有 key 就没有节流语义：每次都落</summary>
    [Fact]
    public void EmptyKey_AlwaysWrites()
    {
        for (int i = 0; i < 3; i++)
        {
            LogThrottle.Warn(LogCategory.Device, string.Empty, $"marker-nokey-{i}", TimeSpan.FromMinutes(5));
        }

        Assert.Equal(3, _capture.Messages("marker-nokey").Count());
    }

    /// <summary>并发打同一 key：只能有一条落盘，其余全部计入被压次数</summary>
    [Fact]
    public void ConcurrentCalls_SameKey_WriteOnce()
    {
        const string key = "throttle-concurrent";
        Parallel.For(0, 200, _ => LogThrottle.Info(LogCategory.External, key, "marker-concurrent", TimeSpan.FromMinutes(10)));

        Assert.Single(_capture.Messages("marker-concurrent"));
    }

    /// <summary>级别与分类必须原样透传（分类是筛选维度的唯一来源，不能被节流改掉）</summary>
    [Fact]
    public void Categories_AndLevels_ArePreserved()
    {
        LogThrottle.Debug(LogCategory.Test, "key-level", "marker-level", TimeSpan.FromMinutes(5));

        CapturingLogger.Captured captured = Assert.Single(
            _capture.Entries,
            static e => e.Message.StartsWith("marker-level", StringComparison.Ordinal));
        Assert.Equal(LogLevel.Debug, captured.Level);
        Assert.Equal(LogCategory.Test, captured.Category);
    }

    /// <summary>被节流掉的调用不得占用窗口起点之后的位次：窗口到期后计数归零</summary>
    [Fact]
    public void SuppressedCounter_ResetsAfterWindow()
    {
        const string key = "throttle-reset";
        TimeSpan window = TimeSpan.FromMilliseconds(60);

        LogThrottle.Info(LogCategory.System, key, "marker-reset-1", window);
        LogThrottle.Info(LogCategory.System, key, "marker-reset-suppressed", window);
        Thread.Sleep(120);
        LogThrottle.Info(LogCategory.System, key, "marker-reset-2", window);
        Thread.Sleep(120);
        LogThrottle.Info(LogCategory.System, key, "marker-reset-3", window);

        string[] written = _capture.Messages("marker-reset").ToArray();
        Assert.Equal(3, written.Length);
        // 第 2、3 条各自只压掉了紧接着的那一次，计数不累计
        Assert.DoesNotContain("另有 2 次", written[2]);
    }

    /// <summary>最小实现的 IAppLogger：只关心 Log 调用，其余成员不参与断言</summary>
    private sealed class CapturingLogger : IAppLogger
    {
        private readonly List<Captured> _entries = [];

        public sealed record Captured(LogLevel Level, LogCategory Category, string Message, string Source);

        public IReadOnlyList<Captured> Entries
        {
            get
            {
                lock (_entries)
                {
                    return [.. _entries];
                }
            }
        }

        /// <summary>按消息前缀取原始消息（节流会把补充说明拼在末尾，故用前缀筛）</summary>
        public IEnumerable<string> Messages(string prefix)
            => Entries.Where(e => e.Message.StartsWith(prefix, StringComparison.Ordinal)).Select(static e => e.Message);

        public int MaxLogEntries { get; set; } = 5000;

        public event EventHandler<LogEntry>? LogEntryAdded;

        public event EventHandler? LogEntryCleared;

        public void Log(LogLevel level, string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System)
        {
            lock (_entries)
            {
                _entries.Add(new Captured(level, category, message, source));
            }
            LogEntryAdded?.Invoke(this, new LogEntry { Level = level, Category = category, Message = message, Source = source });
        }

        public void Verbose(string message, string source = "", LogCategory category = LogCategory.System) => Log(LogLevel.Verbose, message, null, source, category);

        public void Debug(string message, string source = "", LogCategory category = LogCategory.System) => Log(LogLevel.Debug, message, null, source, category);

        public void Info(string message, string source = "", LogCategory category = LogCategory.System) => Log(LogLevel.Information, message, null, source, category);

        public void Warn(string message, string source = "", LogCategory category = LogCategory.System) => Log(LogLevel.Warning, message, null, source, category);

        public void Error(string message, string source = "", LogCategory category = LogCategory.System) => Log(LogLevel.Error, message, null, source, category);

        public void Error(string message, Exception? exception, string source = "", LogCategory category = LogCategory.System) => Log(LogLevel.Error, message, exception, source, category);

        public void Error(Exception exception, string source = "", LogCategory category = LogCategory.System) => Log(LogLevel.Error, exception.Message, exception, source, category);

        public void Fatal(string message, Exception? exception = null, string source = "", LogCategory category = LogCategory.System) => Log(LogLevel.Fatal, message, exception, source, category);

        public bool IsEnabled(LogLevel level) => true;

        public IReadOnlyList<LogEntry> GetLogEntries() => [];

        public void ClearLogs()
        {
            lock (_entries)
            {
                _entries.Clear();
            }
            LogEntryCleared?.Invoke(this, EventArgs.Empty);
        }

        public Task<bool> ExportLogsAsync(string filePath, LogExportFormat format = LogExportFormat.Text) => Task.FromResult(false);

        public void Dispose()
        {
        }
    }
}
