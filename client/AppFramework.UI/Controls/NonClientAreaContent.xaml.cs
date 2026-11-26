using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Themes;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// NonClientAreaContent.xaml 的交互逻辑
    /// </summary>
    public partial class NonClientAreaContent : UserControl, System.ComponentModel.INotifyPropertyChanged
    {

        public static readonly DependencyProperty IsTopmostCheckedProperty = DependencyProperty.Register("IsTopmostChecked", typeof(bool), typeof(NonClientAreaContent), new PropertyMetadata(false));
        public static readonly DependencyProperty SelectedLanguageProperty = DependencyProperty.Register("SelectedLanguage", typeof(CultureInfo), typeof(NonClientAreaContent), new PropertyMetadata(new CultureInfo("zh-CN"), OnSelectedLanguageChanged));

        public bool IsTopmostChecked
        {
            get { return (bool)GetValue(IsTopmostCheckedProperty); }
            set { SetValue(IsTopmostCheckedProperty, value); }
        }

        public CultureInfo SelectedLanguage
        {
            get { return (CultureInfo)GetValue(SelectedLanguageProperty); }
            set { SetValue(SelectedLanguageProperty, value); }
        }

        private List<ThemeOption> _themeItems = [];
        /// <summary>
        /// 主题选项集合（标题栏主题菜单数据源，ThemeInfo 已内置订阅语言变更自动刷新 Name）
        /// </summary>
        public List<ThemeOption> ThemeItems
        {
            get { return _themeItems; }
            private set
            {
                _themeItems = value;
                OnPropertyChanged(nameof(ThemeItems));
            }
        }

        /// <summary>
        /// SelectedLanguage属性变更回调
        /// </summary>
        private static void OnSelectedLanguageChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is NonClientAreaContent control && e.NewValue is CultureInfo newCulture)
            {
                // 更新语言菜单项的选中状态
                foreach (var item in control.LanguageMenuItems)
                {
                    item.IsSelected = item.CultureInfo.Name == newCulture.Name;
                }
            }
        }

        /// <summary>
        /// 语言选项类
        /// </summary>
        public class LanguageOption : ReactiveObject
        {

            private CultureInfo _cultureInfo = new("zh-CN");
            public CultureInfo CultureInfo
            {
                get => _cultureInfo;
                set => this.RaiseAndSetIfChanged(ref _cultureInfo, value);
            }

            private string _displayName = string.Empty;
            public string DisplayName
            {
                get => _displayName;
                set => this.RaiseAndSetIfChanged(ref _displayName, value);
            }

            private string _flagPath = string.Empty;
            public string FlagPath
            {
                get => _flagPath;
                set => this.RaiseAndSetIfChanged(ref _flagPath, value);
            }

            private bool _isSelected;
            public bool IsSelected
            {
                get => _isSelected;
                set => this.RaiseAndSetIfChanged(ref _isSelected, value);
            }
        }

        /// <summary>
        /// 主题选项类（包装 ThemeInfo，IsSelected 驱动主题卡片选中视觉，与语言选项同构）
        /// </summary>
        public class ThemeOption : ReactiveObject
        {
            public ThemeInfo ThemeInfo { get; set; } = new();

            private bool _isSelected;
            public bool IsSelected
            {
                get => _isSelected;
                set => this.RaiseAndSetIfChanged(ref _isSelected, value);
            }
        }

        private List<LanguageOption> _languageMenuItems = [];
        /// <summary>
        /// 语言菜单项集合
        /// </summary>
        public List<LanguageOption> LanguageMenuItems
        {
            get { return _languageMenuItems; }
            private set
            {
                _languageMenuItems = value;
                OnPropertyChanged(nameof(LanguageMenuItems));
            }
        }

        private ReactiveCommand<CultureInfo, RxVoid>? _changeLanguageCommand;
        /// <summary>
        /// 切换语言命令（宿主窗口绑定的 ViewModel 命令；带变更通知，保证菜单项创建后能获取到命令）
        /// </summary>
        public ReactiveCommand<CultureInfo, RxVoid>? ChangeLanguageCommand
        {
            get { return _changeLanguageCommand; }
            set
            {
                _changeLanguageCommand = value;
                OnPropertyChanged(nameof(ChangeLanguageCommand));
            }
        }

        public NonClientAreaContent()
        {
            InitializeComponent();

            // 初始化语言选项
            InitializeLanguageOptions();
            LanguageList.ItemsSource = LanguageMenuItems;
            // 初始化主题选项
            InitializeThemeOptions();

            LanguageManager.Instance.PropertyChanged += Language_PropertyChanged;
        }

        private void Language_PropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            var currentCulture = CultureInfo.CurrentUICulture;
            // 直接更新语言菜单项的选中状态，确保UI立即反映变化
            foreach (var item in LanguageMenuItems)
            {
                item.IsSelected = item.CultureInfo.Name == currentCulture.Name;
            }
        }

        /// <summary>
        /// 属性变更通知事件
        /// </summary>
        public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;

        /// <summary>
        /// 触发属性变更通知
        /// </summary>
        /// <param name="propertyName">属性名</param>
        protected virtual void OnPropertyChanged(string propertyName)
        {
            PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
        }

        /// <summary>
        /// 初始化主题选项：填充主题菜单数据源，同步当前选中主题，并订阅主题变更事件
        /// （软件设置页等外部入口切换主题时保持选中态同步）
        /// </summary>
        private void InitializeThemeOptions()
        {
            var options = new List<ThemeOption>();
            var currentType = ThemeManager.Instance.NowThemeModel.ThemeType;
            foreach (var themeInfo in ThemeManager.GetThemeInfos())
            {
                options.Add(new ThemeOption { ThemeInfo = themeInfo, IsSelected = themeInfo.ThemeType == currentType });
            }

            ThemeItems = options;
            ThemeList.ItemsSource = ThemeItems;
            ThemeManager.Instance.ThemeChanged += OnThemeChanged;
        }

        /// <summary>
        /// 主题变更回调：同步主题菜单选中项（外部入口切换主题时调用）
        /// </summary>
        private void OnThemeChanged()
        {
            Dispatcher.Invoke(() => UpdateThemeSelection(ThemeManager.Instance.NowThemeModel.ThemeType));
        }

        /// <summary>
        /// 更新主题选项选中态（驱动卡片选中背景块与角标勾的渐显渐隐）
        /// </summary>
        private void UpdateThemeSelection(ThemeTypes themeType)
        {
            foreach (var item in ThemeItems)
            {
                item.IsSelected = item.ThemeInfo.ThemeType == themeType;
            }
        }

        private void InitializeLanguageOptions()
        {
            LanguageMenuItems = [];

            try
            {
                // 定义支持的语言列表
                var supportedLanguages = LanguageManager.GetLanguageInfos();

                // 获取当前语言
                var currentCulture = CultureInfo.CurrentUICulture;

                var updatedMenuItems = new List<LanguageOption>();
                // 添加语言选项
                foreach (var lang in supportedLanguages)
                {
                    updatedMenuItems.Add(new LanguageOption
                    {
                        CultureInfo = lang.CultureInfo,
                        DisplayName = lang.DisplayName,
                        FlagPath = lang.FlagPath,
                        IsSelected = currentCulture.Name == lang.Code
                    });
                }

                LanguageMenuItems = updatedMenuItems;
            }
            catch (Exception)
            {
                // 处理异常，添加默认语言
                var lang = new LanguageInfo();
                LanguageMenuItems.Add(new LanguageOption
                {
                    CultureInfo = lang.CultureInfo,
                    DisplayName = lang.DisplayName,
                    FlagPath = lang.FlagPath,
                    IsSelected = true
                });
            }
        }

        /// <summary>
        /// 切换语言
        /// </summary>
        /// <param name="cultureInfo">目标语言文化信息</param>
        private void ChangeLanguage(CultureInfo cultureInfo)
        {
            if (cultureInfo != null)
            {
                // 更新SelectedLanguage属性
                SelectedLanguage = cultureInfo;

                // 直接更新语言菜单项的选中状态，确保UI立即反映变化
                foreach (var item in LanguageMenuItems)
                {
                    item.IsSelected = item.CultureInfo.Name == cultureInfo.Name;
                }
            }
        }

        /// <summary>
        /// 语言菜单项点击：更新选中态并执行语言切换，随后收起菜单
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        private void LanguageMenuItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is LanguageOption languageOption)
            {
                // 即时更新选中态视觉
                ChangeLanguage(languageOption.CultureInfo);
                // 执行实际语言切换（宿主窗口绑定的 ViewModel 命令；
                // ReactiveCommand 的 CanExecute 为可观察属性、ICommand 实现为显式接口，需转 ICommand 调用）
                if (ChangeLanguageCommand is ICommand command && command.CanExecute(languageOption.CultureInfo))
                {
                    command.Execute(languageOption.CultureInfo);
                }
            }
            // 选择后收起菜单（与主题菜单交互一致）
            LanguagePopup.IsOpen = false;
        }

        /// <summary>
        /// 主题卡片点击：更新选中态、应用主题并收起菜单（与语言菜单同一交互模式）
        /// </summary>
        private void ThemeItem_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is ThemeOption option)
            {
                // 即时更新选中态视觉
                UpdateThemeSelection(option.ThemeInfo.ThemeType);
                ThemeManager.Instance.ChangeTheme(option.ThemeInfo.ThemeType);
            }
            // 选择后收起菜单（Ant Design Dropdown 交互）
            ThemePopup.IsOpen = false;
        }

        /// <summary>
        /// 主题菜单弹出：右对齐按钮定位（弹窗较宽，避免溢出窗口右缘；24 为容器 Margin 12×2 的补偿）
        /// </summary>
        private void ThemePopup_Opened(object sender, EventArgs e)
        {
            if (ThemePopup.Child is FrameworkElement child)
            {
                ThemePopup.HorizontalOffset = ThemeSwitchBtn.ActualWidth - child.ActualWidth - 24;
            }
        }

        /// <summary>
        /// 语言菜单弹出：右对齐按钮定位（同上）
        /// </summary>
        private void LanguagePopup_Opened(object sender, EventArgs e)
        {
            if (LanguagePopup.Child is FrameworkElement child)
            {
                LanguagePopup.HorizontalOffset = LanguageSwitchBtn.ActualWidth - child.ActualWidth - 24;
            }
        }

        /// <summary>
        /// 主题菜单关闭：延迟同步按钮勾选态
        /// （Popup 在鼠标按下时先关闭、ToggleButton 在鼠标抬起时才翻转勾选态，直接重置会被随后的翻转覆盖导致菜单瞬间重开，
        /// 故延迟到本次输入处理完成后再重置）
        /// </summary>
        private void ThemePopup_Closed(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => ThemeSwitchBtn.IsChecked = false));
        }

        /// <summary>
        /// 语言菜单关闭：延迟同步按钮勾选态（原因同 ThemePopup_Closed）
        /// </summary>
        private void LanguagePopup_Closed(object sender, EventArgs e)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => LanguageSwitchBtn.IsChecked = false));
        }
    }
}
