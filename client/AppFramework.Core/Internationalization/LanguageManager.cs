using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Resources;
using System.Windows;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Resources.Internationalization.Language;
using HandyControl.Tools;

namespace AppFramework.Core.Internationalization
{
    public class LanguageManager(string? path = null) : ILanguageProvider
    {
        /// <summary>
        /// 资源
        /// </summary>
        private readonly ResourceManager _resourceManager = new(path ?? "AppFramework.Resources.Internationalization.Language.LanguageResource", typeof(LanguageResource).Assembly);

        /// <summary>
        /// 真实实例（懒加载，保持原静态单例的按需创建语义）
        /// </summary>
        private static readonly Lazy<LanguageManager> _lazy = new(() => new LanguageManager());

        private static readonly object SyncRoot = new();

        /// <summary>
        /// 当前语言提供者门面实例：默认真实 <see cref="LanguageManager"/>，可由组合根或单测经
        /// <see cref="SetProvider"/> 替换（仿 <c>AppLogger</c> 门面），使本地化取值可被注入假实现捕获。
        /// </summary>
        private static ILanguageProvider _provider = _lazy.Value;

        /// <summary>
        /// 语言门面：消费者一律经 <c>LanguageManager.Instance[...]</c> 取值，调用形态与 XAML 绑定一律不变；
        /// 返回类型改为 <see cref="ILanguageProvider"/> 以支持被替换为假实现。
        /// </summary>
        public static ILanguageProvider Instance
        {
            get
            {
                lock (SyncRoot)
                {
                    return _provider;
                }
            }
        }

        /// <summary>
        /// 替换语言门面实例：组合根注入真实实现、单测注入假实现；传 null 恢复默认真实实例。
        /// </summary>
        public static void SetProvider(ILanguageProvider? provider)
        {
            lock (SyncRoot)
            {
                _provider = provider ?? _lazy.Value;
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// 索引器的写法，传入字符串的下标
        /// </summary>
        /// <param name="name"></param>
        /// <returns></returns>
        /// <exception cref="ArgumentNullException"></exception>
        public string this[string name]
        {
            get
            {
                if (string.IsNullOrEmpty(name))
                {
                    return string.Empty;
                }

                string? value = _resourceManager.GetString(name);
                if (value is null)
                {
                    // 缺键防呆：到这一步说明该键在所有语言（含不变文化默认 resx）里都不存在，
                    // 多因键名拼写错误或漏配。记 Error + Debug 断言，并返回可读占位 "[键名]"
                    // 而非空串，避免界面静默空白把漏配藏起来。Release 构建下 Debug.Fail 由
                    // [Conditional("DEBUG")] 自动剔除，不影响产线。允许“缺键即回退原值”的探测型
                    // 调用点应改用 TryGet，不走这里的防呆。
                    AppLogger.Error($"国际化缺键：资源键 \"{name}\" 未在任何语言资源中定义", source: nameof(LanguageManager), category: LogCategory.System);
                    Debug.Fail($"Missing resource key: {name}");
                    return $"[{name}]";
                }

                return value;
            }
        }

        /// <summary>
        /// 尝试按键取值：键缺失时返回 null（不记日志、不断言）。
        /// 供“按约定动态组合键、缺失即回退原始值”的探测型调用点使用（如枚举选项 ARC_Option_*、
        /// 曲线选项的模块声明键），这类缺失属于正常降级，不应触发索引器的漏配防呆。
        /// </summary>
        public string? TryGet(string name)
        {
            if (string.IsNullOrEmpty(name))
            {
                return null;
            }

            return _resourceManager.GetString(name);
        }

        public static CultureInfo CurrentCulture { get; private set; } = CultureInfo.CurrentCulture;

        /// <summary>
        /// 列出全部资源键（只列键不列值，值一律用索引器取，才带按语言的回退解析）。
        /// 给全站文案搜索建索引用：界面文字都是 LanguageManager.Instance[KEY]，键名就是
        /// “这一页会出现哪些文案”的事实源；取不变文化（默认 resx）的资源集，
        /// 因为卫星程序集的 ResourceSet 只含本语言重写过的项，不含父级回退。
        /// 结果按字符序（Ordinal）排过：ResourceSet 的枚举顺序未作承诺，排一次才保证同一版本每次结果一致。
        /// </summary>
        public IReadOnlyList<string> GetResourceKeys()
        {
            ResourceSet? neutral = _resourceManager.GetResourceSet(CultureInfo.InvariantCulture, true, false);
            if (neutral is null)
            {
                return [];
            }

            List<string> keys = [];
            foreach (System.Collections.DictionaryEntry entry in neutral)
            {
                if (entry.Key is string key)
                {
                    keys.Add(key);
                }
            }
            keys.Sort(StringComparer.Ordinal);
            return keys;
        }

        public void ChangeLanguage(CultureInfo cultureInfo)
        {
            CurrentCulture = cultureInfo;
            CultureInfo.CurrentCulture = cultureInfo;
            CultureInfo.CurrentUICulture = cultureInfo;

            if (cultureInfo.Equals(new CultureInfo("zh-CN")))
            {
                ConfigHelper.Instance.SetLang("zh-CN");
            }
            else
            {
                ConfigHelper.Instance.SetLang("en");
            }

            Application.Current.Dispatcher.Thread.CurrentUICulture = cultureInfo;

            // 检查配置文件是否一致
            var settings = ConfigManager.Instance.Get<SoftwareSettings>();
            if (settings != null && !settings.Culture.Equals(cultureInfo))
            {
                settings.Culture = cultureInfo;
                ConfigManager.Instance.Set(settings);
            }

            // 字符串集合，对应资源的值
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("item[]"));
        }

        /// <summary>
        /// 获取所有语言信息
        /// </summary>
        /// <returns></returns>
        public static List<LanguageInfo> GetLanguageInfos()
        {
            return [
                new("cn", "简体中文", new CultureInfo("zh-CN")),
                new("us", "English(US)", new CultureInfo("en-US")),
            ];
        }
    }

    public class LanguageInfo
    {
        private string _flagCode = "cn";
        private string? _displayName = "简体中文";
        private CultureInfo _cultureInfo = new("zh-CN");

        public LanguageInfo()
        {

        }

        public LanguageInfo(string code, string? displayName, CultureInfo cultureInfo)
        {
            _displayName = displayName;
            _cultureInfo = cultureInfo;
            _flagCode = code;
        }

        public string Code { get => _cultureInfo.Name; }
        public string DisplayName { get => string.IsNullOrEmpty(_displayName) ? _cultureInfo.DisplayName : _displayName; set => _displayName = value; }
        public string FlagPath { get => $"pack://application:,,,/AppFramework.Resources;component/Internationalization/Flags/svg/{_flagCode}.svg"; }
        public string FlagCode { get => _flagCode; set => _flagCode = value; }
        public CultureInfo CultureInfo { get => _cultureInfo; set => _cultureInfo = value; }
    }
}
