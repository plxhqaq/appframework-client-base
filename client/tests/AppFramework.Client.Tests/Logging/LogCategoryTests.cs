using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Client.Tests.Logging;

/// <summary>
/// 分类维度的契约：<see cref="LogCategory"/> 与 <see cref="LogCategoryText"/> 的 token 一一对应，
/// 落盘写 token、界面按 <c>LOG_CAT_{token}</c> 取文案、历史解析按 token 反解。
/// <para>
/// 三者共用一个集合，任何一侧加值而另一侧漏改都会让老日志归错类或界面显示空白，
/// 所以「一一对应」这件事必须由断言钉住，不能只靠人工对照。
/// </para>
/// </summary>
public sealed class LogCategoryTests
{
    /// <summary>枚举的全部取值都必须有 token，且 token 互不重复</summary>
    [Fact]
    public void EveryEnumValue_HasDistinctToken()
    {
        LogCategory[] values = Enum.GetValues<LogCategory>();

        Assert.Equal(8, values.Length);
        Assert.Equal(values, LogCategoryText.All);

        string[] tokens = [.. values.Select(static v => LogCategoryText.ToToken(v))];
        Assert.Equal(tokens.Length, tokens.Distinct(StringComparer.Ordinal).Count());
        Assert.Contains("System", tokens);
        Assert.Contains("UserAction", tokens);
        Assert.Contains("Config", tokens);
        Assert.Contains("External", tokens);
        Assert.Contains("Device", tokens);
        Assert.Contains("Test", tokens);
        Assert.Contains("Data", tokens);
        Assert.Contains("Security", tokens);
    }

    /// <summary>token 与枚举双向可逆</summary>
    [Theory]
    [InlineData(LogCategory.System, "System")]
    [InlineData(LogCategory.UserAction, "UserAction")]
    [InlineData(LogCategory.Config, "Config")]
    [InlineData(LogCategory.External, "External")]
    [InlineData(LogCategory.Device, "Device")]
    [InlineData(LogCategory.Test, "Test")]
    [InlineData(LogCategory.Data, "Data")]
    [InlineData(LogCategory.Security, "Security")]
    public void Token_RoundTrips(LogCategory category, string token)
    {
        Assert.Equal(token, LogCategoryText.ToToken(category));
        Assert.Equal(category, LogCategoryText.Parse(token));
        Assert.True(LogCategoryText.IsToken(token));
    }

    /// <summary>未知 token / 空值一律回退 System，且不得被当成分类段</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Bogus")]
    [InlineData("System2")]
    public void UnknownToken_FallsBackToSystemAndIsNotToken(string? token)
    {
        Assert.Equal(LogCategory.System, LogCategoryText.Parse(token));
        Assert.False(LogCategoryText.IsToken(token));
    }

    /// <summary>token 判定与解析都不区分大小写（文件被人工改过大小写仍要能读）</summary>
    [Theory]
    [InlineData("external", LogCategory.External)]
    [InlineData("SECURITY", LogCategory.Security)]
    [InlineData("useraction", LogCategory.UserAction)]
    public void Parse_IsCaseInsensitive(string token, LogCategory expected)
    {
        Assert.Equal(expected, LogCategoryText.Parse(token));
        Assert.True(LogCategoryText.IsToken(token));
    }

    /// <summary>枚举外的数值不得让 token 变成空串（否则文件里会写出空分类段）</summary>
    [Fact]
    public void UndefinedValue_FallsBackToSystemToken()
    {
        Assert.Equal("System", LogCategoryText.ToToken((LogCategory)99));
    }

    /// <summary>本地化键前缀是界面取文案的契约</summary>
    [Fact]
    public void ResourceKeyPrefix_MatchesInterfaceContract()
    {
        Assert.Equal("LOG_CAT_", LogCategoryText.ResourceKeyPrefix);
    }

    /// <summary>
    /// 新建条目的默认值就是「未知即系统」：旧格式日志解析、外部传入缺字段的记录
    /// 都落在这里，不能是未定义的枚举值或空文本。
    /// </summary>
    [Fact]
    public void LogEntry_DefaultsToSystemCategory()
    {
        LogEntry entry = new();

        Assert.Equal(LogCategory.System, entry.Category);
        Assert.Equal("System", entry.CategoryToken);
        Assert.Equal(string.Empty, entry.Message);
        Assert.Equal(string.Empty, entry.Source);
        Assert.Equal(string.Empty, entry.ExceptionText);
        Assert.Null(entry.Exception);
        Assert.False(entry.HasException);
    }

    /// <summary>异常可以只以文本形式存在（历史日志查询无法还原异常对象）</summary>
    [Fact]
    public void LogEntry_HasException_CoversBothExceptionAndText()
    {
        LogEntry fromObject = new() { Exception = new InvalidOperationException("boom") };
        Assert.True(fromObject.HasException);

        LogEntry fromText = new() { ExceptionText = "   at Foo.Bar()" };
        Assert.True(fromText.HasException);
    }
}
