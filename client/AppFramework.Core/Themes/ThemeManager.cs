using System.Collections.ObjectModel;
using System.Windows;
using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;

namespace AppFramework.Core.Themes
{
    public static class ThemeTypesExtensions
    {
        public static string Toi18nString(this ThemeTypes themeTypes)
        {
            return LanguageManager.Instance[$"THEME_{themeTypes}"];
        }
    }

    /// <remarks>
    /// G7-4：本类实现 <see cref="IThemeManager"/>，静态 <see cref="Instance"/> 仍是进程级唯一实例（换肤会改写
    /// Application.Resources 皮肤槽位并广播 ThemeChanged），DI 容器注册的也是同一个实例，
    /// 消费方可经构造函数注入抽象而不必直引具体类型（行为中性）。
    /// </remarks>
    public class ThemeManager : IThemeManager
    {
        public ThemeInfo NowThemeModel { get; set; }

        /// <summary>
        /// 懒加载
        /// </summary>
        private static readonly Lazy<ThemeManager> _lazy = new(() => new ThemeManager());
        public static ThemeManager Instance => _lazy.Value;

        /// <summary>
        /// 主题信息缓存（每主题一个实例；实例自身订阅语言变更事件，缓存保证订阅数量有界且 UI 数据源共享复用）
        /// </summary>
        private static readonly Lazy<List<ThemeInfo>> _themeInfos = new(() => Enum.GetValues(typeof(ThemeTypes)).Cast<ThemeTypes>().Select(x => new ThemeInfo(x)).ToList());

        /// <summary>
        /// 已应用的主题皮肤字典引用（位于 Application.Resources.MergedDictionaries[0] 槽位），切换时按引用替换
        /// </summary>
        private ResourceDictionary? _appliedSkin;

        /// <summary>
        /// 承载画刷/特效的字典路径片段（换肤时需一并重挂，见 RefreshBrushDictionaries）。
        /// G4-3: 由组合根注入以避免硬编码装配名，默认值为当前 UI 工程画刷字典。
        /// </summary>
        public static string BrushDictionarySourceFragment { get; set; } = "AppFramework.UI;component/Themes/AntBrushes.xaml";

        // 新增：主题变更事件，供视图模型订阅以同步选择状态
        public event Action? ThemeChanged;

        private ThemeManager()
        {
            NowThemeModel = GetThemeInfoByType(ThemeTypes.BlueLight);
        }

        public ThemeInfo ChangeTheme(ThemeTypes themeType, bool isForcedRefresh = false)
        {
            if (!themeType.Equals(NowThemeModel.ThemeType) || isForcedRefresh)
            {
                var newModel = GetThemeInfoByType(themeType);

                // 获取当前应用程序的资源字典集合
                // 槽位不变式：MergedDictionaries[0] 为主题皮肤槽位（Skin 字典，内部合并 Colors）。
                // 严禁整体 Clear——会同时抹掉应用级样式字典（AntBrushes/AntMotion/控件样式库），仅替换该槽位。
                var mergedDictionaries = Application.Current.Resources.MergedDictionaries;
                try
                {
                    var newSkin = newModel.StyleResource ?? throw new InvalidOperationException($"主题皮肤资源不存在：{newModel.StyleResourcePath}");

                    if (_appliedSkin != null && mergedDictionaries.Contains(_appliedSkin))
                    {
                        mergedDictionaries.Remove(_appliedSkin);
                    }
                    else if (mergedDictionaries.Count > 0 && IsThemeSkinDictionary(mergedDictionaries[0]))
                    {
                        // 首次切换：App.xaml 预设的皮肤位于索引 0，替换之
                        mergedDictionaries.RemoveAt(0);
                    }

                    mergedDictionaries.Insert(0, newSkin);
                    RefreshBrushDictionaries(mergedDictionaries);
                    _appliedSkin = newSkin;
                    NowThemeModel = newModel;
                }
                catch (Exception ex)
                {
                    // 出错时恢复到默认主题皮肤（仅回退槽位，不影响其余样式字典）
                    try
                    {
                        var fallback = GetThemeInfoByType(ThemeTypes.BlueLight).StyleResource;
                        if (fallback != null)
                        {
                            if (_appliedSkin != null && mergedDictionaries.Contains(_appliedSkin))
                            {
                                mergedDictionaries.Remove(_appliedSkin);
                            }
                            mergedDictionaries.Insert(0, fallback);
                            RefreshBrushDictionaries(mergedDictionaries);
                            _appliedSkin = fallback;
                        }
                        NowThemeModel = GetThemeInfoByType(ThemeTypes.BlueLight);
                    }
                    catch
                    {
                        // 忽略回退过程中的二次异常
                    }
                    throw new Exception($"{LanguageManager.Instance["SY_SwitchText"]}{LanguageManager.Instance["SY_CommonDelimiter"]}{LanguageManager.Instance["SY_ThemeText"]}{LanguageManager.Instance["SY_CommonDelimiter"]}{LanguageManager.Instance["SY_ErrorOccurredText"]}{LanguageManager.Instance["SY_Colon"]}" + ex.Message, ex);

                }

                // 通知主题已变更，供UI同步选择
                ThemeChanged?.Invoke();
            }

            // 检查配置文件是否一致
            var settings = ConfigManager.Instance.Get<SoftwareSettings>();
            if (settings != null && !settings.Theme.Equals(NowThemeModel.ThemeType))
            {
                settings.Theme = NowThemeModel.ThemeType;
                ConfigManager.Instance.Set(settings);
            }

            return NowThemeModel;
        }

        /// <summary>
        /// 判断字典是否为项目主题皮肤字典（路径含 Themes/Basic/Skin；兼容 HandyControl 标准皮肤名，防误删样式字典）
        /// </summary>
        private static bool IsThemeSkinDictionary(ResourceDictionary dictionary)
        {
            var source = dictionary.Source?.OriginalString ?? string.Empty;
            return source.Contains("/Themes/Basic/Skin")
                || source.Contains("SkinDefault")
                || source.Contains("SkinDark")
                || source.Contains("SkinViolet");
        }

        /// <summary>
        /// 重挂“属性以 DynamicResource 引用 Color 键”的画刷/特效字典（当前仅 AntBrushes）。
        /// WPF 中定义于 ResourceDictionary 内、属性值引用其它字典键的 Freezable（如 SolidColorBrush.Color、
        /// DropShadowEffect.Color），其 deferred 求值仅发生一次并只订阅首次命中的那本字典；皮肤字典被整体
        /// 替换后不会重新求值（实测：Color 键已取到新值，而画刷实例仍为旧色），导致换肤需重启才生效。
        /// 以同一 Source 重建字典实例可让其中的 Freezable 在新皮肤上下文重新求值，画刷立即更新。
        /// </summary>
        private static void RefreshBrushDictionaries(Collection<ResourceDictionary> mergedDictionaries)
        {
            for (var i = 0; i < mergedDictionaries.Count; i++)
            {
                var source = mergedDictionaries[i].Source?.OriginalString;
                if (!string.IsNullOrEmpty(source) && source.Contains(BrushDictionarySourceFragment))
                {
                    mergedDictionaries[i] = new ResourceDictionary { Source = new Uri(source) };
                }
            }
        }

        public static List<ThemeInfo> GetThemeInfos()
        {
            return _themeInfos.Value;
        }

        private static ThemeInfo GetThemeInfoByType(ThemeTypes themeType)
        {
            return GetThemeInfos().First(x => x.ThemeType == themeType);
        }
    }
}
