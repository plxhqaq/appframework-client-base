using System.ComponentModel;
using System.Windows;
using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Internationalization;

namespace AppFramework.Core.Themes
{
    public class ThemeInfo : INotifyPropertyChanged
    {
        private string _colorResourcePath = string.Empty;

        private string _styleResourcePath = string.Empty;

        private ThemeTypes _themeType = ThemeTypes.BlueLight;

        public string Name { get => ThemeType.Toi18nString(); }

        public string IconPath { get => $"pack://application:,,,/AppFramework.Resources;component/Themes/Icon/{ThemeType}.svg"; }

        public ResourceDictionary? ColorResource { get => string.IsNullOrEmpty(_colorResourcePath) ? null : new() { Source = new Uri(_colorResourcePath, UriKind.RelativeOrAbsolute) }; }

        public ResourceDictionary? StyleResource { get => string.IsNullOrEmpty(_styleResourcePath) ? null : new() { Source = new Uri(_styleResourcePath, UriKind.RelativeOrAbsolute) }; }

        public string ColorResourcePath { get => _colorResourcePath; set => _colorResourcePath = value; }
        public string StyleResourcePath { get => _styleResourcePath; set => _styleResourcePath = value; }
        public ThemeTypes ThemeType { get => _themeType; set => _themeType = value; }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        /// <summary>
        /// 资源路径按「家族 + 模式」公式生成：Colors{Family}{Mode}.xaml / Skin{Family}{Mode}.xaml
        /// （Family 如 CoralRed；Mode 为 Light/Dark/DeepDark）。
        /// 皮肤文件内部合并对应 Colors 文件，主题切换仅需替换皮肤字典（见 ThemeManager.ChangeTheme）。
        /// </summary>
        private void Init()
        {
            var name = _themeType.ToString();
            var mode = name.EndsWith("DeepDark") ? "DeepDark" : name.EndsWith("Dark") ? "Dark" : "Light";
            var family = name[..^mode.Length];

            _colorResourcePath = $"pack://application:,,,/AppFramework.Resources;component/Themes/Basic/Colors/Colors{family}{mode}.xaml";
            _styleResourcePath = $"pack://application:,,,/AppFramework.Resources;component/Themes/Basic/Skin{family}{mode}.xaml";
        }

        public ThemeInfo(ThemeTypes themeType = ThemeTypes.BlueLight)
        {
            ThemeType = themeType;
            Init();

            // 订阅语言变更以刷新Name显示（实例由 ThemeManager 静态缓存，订阅数量有界，不会随切换泄漏）
            LanguageManager.Instance.PropertyChanged += LanguageManager_PropertyChanged;
        }

        private void LanguageManager_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "item[]")
            {
                OnPropertyChanged(nameof(Name));
            }
        }
    }
}
