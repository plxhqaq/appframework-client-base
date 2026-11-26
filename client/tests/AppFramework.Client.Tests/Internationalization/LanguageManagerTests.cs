using AppFramework.Core.Internationalization;

namespace AppFramework.Client.Tests.Internationalization;

/// <summary>
/// 国际化管理器 <see cref="LanguageManager"/> 的取值契约（G2-6 缺键防呆中「可确定性验证」的那部分）。
///
/// 只锁定不触发 Debug.Fail 的分支：空键短路返回空串、既有键取到非空值、以及 TryGet 的
/// null / 取值语义（探测型调用点如枚举/曲线选项靠它做「缺键即回退原值」）。索引器对
/// 「所有语言皆无」的键会走 Debug.Fail，其在测试主机内的行为随宿主而定，故不在此断言。
/// </summary>
[Collection("LanguageFacade")]
public sealed class LanguageManagerTests
{
    private const string KnownKey = "LIV_LoginTitle";
    private const string MissingKey = "__DEFINITELY_NOT_A_KEY_9F3C7A__";

    [Fact]
    public void Indexer_ExistingKey_ReturnsNonEmpty()
    {
        Assert.False(string.IsNullOrEmpty(LanguageManager.Instance[KnownKey]));
    }

    [Fact]
    public void Indexer_EmptyKey_ReturnsEmpty()
    {
        // 空/未声明键名短路返回空串，保留调用点「未声明即降级」的正常语义，不触发防呆
        Assert.Equal(string.Empty, LanguageManager.Instance[string.Empty]);
    }

    [Fact]
    public void TryGet_ExistingKey_MatchesIndexer()
    {
        string? viaTry = LanguageManager.Instance.TryGet(KnownKey);

        Assert.NotNull(viaTry);
        Assert.Equal(LanguageManager.Instance[KnownKey], viaTry);
    }

    [Fact]
    public void TryGet_EmptyKey_ReturnsNull()
    {
        Assert.Null(LanguageManager.Instance.TryGet(string.Empty));
    }

    [Fact]
    public void TryGet_MissingKey_ReturnsNull_WithoutThrowing()
    {
        // TryGet 对缺失键静默返回 null（与索引器的告警/占位防呆相对），供探测降级使用
        Assert.Null(LanguageManager.Instance.TryGet(MissingKey));
    }

    [Fact]
    public void GetResourceKeys_ContainsKnownKey()
    {
        IReadOnlyList<string> keys = LanguageManager.Instance.GetResourceKeys();

        Assert.NotEmpty(keys);
        Assert.Contains(KnownKey, keys);
    }
}
