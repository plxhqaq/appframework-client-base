using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.LogHelper.Query;

namespace AppFramework.Client.Tests.Logging;

/// <summary>
/// 日志文件行解析器（<see cref="LogFileParser"/>）契约：
/// 它是「历史日志查询」与「日志输出模板」之间唯一的解析入口，模板一改这里必须同步。
/// 四个兼容面都要钉住：新格式带分类、旧格式无分类（回退 System）、旧文件里实际输出的
/// 级别全称、异常续行归并。
/// </summary>
public sealed class LogFileParserTests
{
    /// <summary>当前模板 <c>{ts} [T:tid] [src] [cat] {lvl:u3} - {msg}</c> 一行</summary>
    [Fact]
    public void TryParse_CurrentFormat_KeepsCategoryAndShortLevel()
    {
        const string line = "2026-10-23 09:15:01,123 [T:17] [Upload] [External] INF - 结果上传完成：SN=A1";

        Assert.True(LogFileParser.TryParse(line, out LogEntry? entry));
        Assert.NotNull(entry);
        Assert.Equal(new DateTime(2026, 10, 23, 9, 15, 1, 123), entry!.Time);
        Assert.Equal(17, entry.ThreadId);
        Assert.Equal("Upload", entry.Source);
        Assert.Equal(LogCategory.External, entry.Category);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("结果上传完成：SN=A1", entry.Message);
        Assert.False(entry.HasException);
    }

    /// <summary>旧文件：<c>[ThreadID:n]</c> + 无分类段 + 级别全称</summary>
    [Fact]
    public void TryParse_LegacyFormat_FallsBackToSystemCategory()
    {
        const string line = "2026-10-23 09:15:01,123 [ThreadID:42] [System] Information - 应用程序启动";

        Assert.True(LogFileParser.TryParse(line, out LogEntry? entry));
        Assert.NotNull(entry);
        Assert.Equal(42, entry!.ThreadId);
        Assert.Equal(LogCategory.System, entry.Category);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("应用程序启动", entry.Message);
    }

    /// <summary>三字码与全称必须一一对上（模板改过之后老文件仍要能读）</summary>
    [Theory]
    [InlineData("VRB", LogLevel.Verbose)]
    [InlineData("Verbose", LogLevel.Verbose)]
    [InlineData("DBG", LogLevel.Debug)]
    [InlineData("Debug", LogLevel.Debug)]
    [InlineData("INF", LogLevel.Information)]
    [InlineData("Information", LogLevel.Information)]
    [InlineData("WRN", LogLevel.Warning)]
    [InlineData("Warning", LogLevel.Warning)]
    [InlineData("ERR", LogLevel.Error)]
    [InlineData("Error", LogLevel.Error)]
    [InlineData("FTL", LogLevel.Fatal)]
    [InlineData("Fatal", LogLevel.Fatal)]
    public void TryParse_LevelTokens_MapToSameLevel(string token, LogLevel expected)
    {
        string line = $"2026-10-23 09:15:01,123 [T:1] [Sys] [System] {token} - x";

        Assert.True(LogFileParser.TryParse(line, out LogEntry? entry));
        Assert.Equal(expected, entry!.Level);
    }

    /// <summary>第二段方括号不是已知分类时不能丢信息：合回来源段</summary>
    [Fact]
    public void TryParse_UnknownSecondBracket_MergesIntoSource()
    {
        const string line = "2026-10-23 09:15:01,123 [T:1] [Http] [GET] INF - HTTP GET /api/ping → 200";

        Assert.True(LogFileParser.TryParse(line, out LogEntry? entry));
        Assert.Equal(LogCategory.System, entry!.Category);
        Assert.Equal("Http GET", entry.Source);
        Assert.Equal("HTTP GET /api/ping → 200", entry.Message);
    }

    /// <summary>异常续行（不匹配头行格式的行）追加到上一条的异常文本</summary>
    [Fact]
    public void AppendContinuation_AccumulatesLinesIntoExceptionText()
    {
        const string head = "2026-10-23 09:15:01,123 [T:1] [Sys] [System] ERR - 处理失败";
        Assert.True(LogFileParser.TryParse(head, out LogEntry? entry));

        LogFileParser.AppendContinuation(entry!, "System.InvalidOperationException: boom");
        LogFileParser.AppendContinuation(entry!, "   at Foo.Bar()");

        Assert.True(entry!.HasException);
        Assert.Contains("InvalidOperationException", entry.ExceptionText);
        Assert.Contains("at Foo.Bar()", entry.ExceptionText);
        Assert.Equal(2, entry.ExceptionText.Split(Environment.NewLine).Length);
    }

    /// <summary>空行与脏行不得抛异常，也不得产生条目</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("这是一行没有任何时间戳的说明文字")]
    [InlineData("2026-10-23 09:15:01,123 [T:1] [Sys] [System] XYZ - 未知级别")]
    public void TryParse_DirtyLine_ReturnsFalseWithoutThrowing(string? line)
    {
        Assert.False(LogFileParser.TryParse(line, out LogEntry? entry));
        Assert.Null(entry);
    }
}
