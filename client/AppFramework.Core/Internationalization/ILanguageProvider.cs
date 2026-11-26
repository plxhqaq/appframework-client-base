using System.ComponentModel;
using System.Globalization;

namespace AppFramework.Core.Internationalization
{
    /// <summary>
    /// 本地化提供者的对外消费契约（D2 · G7-4 静态单例分层）。
    /// 是 <see cref="LanguageManager"/> 中被消费者经 <c>LanguageManager.Instance</c> 实际访问的成员集合：
    /// 索引器取值、<see cref="TryGet"/>、<see cref="GetResourceKeys"/>、<see cref="ChangeLanguage"/> 与
    /// <see cref="INotifyPropertyChanged"/>（语言切换通知）。
    /// <para>
    /// 抽出本接口的目的与 <c>AppLogger</c>/<c>IAppLogger</c> 同构：让 <c>LanguageManager.Instance</c>
    /// 退化为「默认真实现、可由组合根或单测替换」的静态门面——单测注入假提供者即可捕获本地化取值，
    /// 而 1052 个 <c>LanguageManager.Instance[...]</c> 调用点与 XAML 索引器绑定一律不动。
    /// </para>
    /// </summary>
    public interface ILanguageProvider : INotifyPropertyChanged
    {
        /// <summary>
        /// 按键取当前语言文案；键在所有语言皆缺失时走防呆（记 Error + 返回 <c>[键名]</c> 占位）。
        /// </summary>
        string this[string name] { get; }

        /// <summary>
        /// 尝试按键取值：键缺失时返回 null（不记日志、不断言），供探测型「缺键即回退原值」调用点使用。
        /// </summary>
        string? TryGet(string name);

        /// <summary>
        /// 列出全部资源键（不变文化默认 resx，按字符序排好），供全站文案搜索建索引使用。
        /// </summary>
        IReadOnlyList<string> GetResourceKeys();

        /// <summary>
        /// 切换当前 UI 语言并广播 <see cref="INotifyPropertyChanged"/>（item[]）通知。
        /// </summary>
        void ChangeLanguage(CultureInfo cultureInfo);
    }
}
