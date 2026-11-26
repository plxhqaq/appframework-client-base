using System.ComponentModel;
using System.Globalization;
using AppFramework.Core.Internationalization;

namespace AppFramework.Client.Tests.Internationalization;

/// <summary>
/// D2（G7-4）语言门面可替换性的行为护栏：注入 <see cref="FakeLanguageProvider"/> 后，
/// 经 <c>LanguageManager.Instance</c> 的取值必须命中的是假实现；<c>SetProvider(null)</c> 后恢复默认真实实例。
/// 与 <see cref="LanguageManagerTests"/> 同处一个 xUnit 集合，序列化执行，避免并发改写全局门面实例。
/// </summary>
[Collection("LanguageFacade")]
public sealed class LanguageFacadeBehaviorTests
{
    private const string KnownKey = "LIV_LoginTitle";

    [Fact]
    public void SetProvider_ReplacesInstance_AndNullRestoresDefault()
    {
        var fake = new FakeLanguageProvider();
        try
        {
            LanguageManager.SetProvider(fake);

            Assert.Same(fake, LanguageManager.Instance);
            Assert.Equal("FAKE:ANY_KEY", LanguageManager.Instance["ANY_KEY"]);
            Assert.Equal("FAKE-TRY", LanguageManager.Instance.TryGet("x"));
        }
        finally
        {
            LanguageManager.SetProvider(null);
        }

        // 恢复默认后回到真实实现：可取到既有键的非空文案，且不再是假实例。
        Assert.NotSame(fake, LanguageManager.Instance);
        Assert.False(string.IsNullOrEmpty(LanguageManager.Instance[KnownKey]));
    }

    /// <summary>最小假语言提供者：只用于证明门面可被替换与恢复，不触资源。</summary>
    private sealed class FakeLanguageProvider : ILanguageProvider
    {
        // 显式空访问器，避免 CS0067（事件从未被触发）新增告警。
        public event PropertyChangedEventHandler? PropertyChanged { add { } remove { } }

        public string this[string name] => $"FAKE:{name}";

        public string? TryGet(string name) => "FAKE-TRY";

        public IReadOnlyList<string> GetResourceKeys() => ["FAKE-KEY"];

        public void ChangeLanguage(CultureInfo cultureInfo)
        {
        }
    }
}
