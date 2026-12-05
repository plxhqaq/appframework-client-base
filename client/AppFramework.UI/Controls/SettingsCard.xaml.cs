using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 设置卡片容器（标题行 / 内容区 / 底部操作区）。外观统一取 SettingCardStyle，
    /// 页面不再自行拼 Border + 标题 + 分隔线的组合。布局规范见 docs/wpf-ui-layout-spec.md §4。
    /// </summary>
    public partial class SettingsCard : UserControl
    {
        public SettingsCard()
        {
            InitializeComponent();
            Loaded += (_, _) => UpdateRegions();
        }

        #region Title

        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(SettingsCard),
            new PropertyMetadata(null, OnRegionPropertyChanged));

        /// <summary>卡片标题；为空且无 <see cref="HeaderExtra"/> 时标题行整体收起。</summary>
        public string? Title
        {
            get => (string?)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        #endregion

        #region HeaderExtra

        public static readonly DependencyProperty HeaderExtraProperty = DependencyProperty.Register(
            nameof(HeaderExtra), typeof(object), typeof(SettingsCard),
            new PropertyMetadata(null, OnRegionPropertyChanged));

        /// <summary>标题右侧槽位（启用开关、勾选等）。</summary>
        public object? HeaderExtra
        {
            get => GetValue(HeaderExtraProperty);
            set => SetValue(HeaderExtraProperty, value);
        }

        #endregion

        #region Body

        public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
            nameof(Body), typeof(object), typeof(SettingsCard), new PropertyMetadata(null));

        /// <summary>
        /// 卡片正文。UserControl 的 <see cref="System.Windows.Controls.ContentControl.Content"/> 已被
        /// 本控件外壳占用，正文必须放到该槽位，不能直接写成 SettingsCard 的子元素。
        /// </summary>
        public object? Body
        {
            get => GetValue(BodyProperty);
            set => SetValue(BodyProperty, value);
        }

        #endregion

        #region Footer

        public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
            nameof(Footer), typeof(object), typeof(SettingsCard),
            new PropertyMetadata(null, OnRegionPropertyChanged));

        /// <summary>底部操作区；非空时自动带 1px 分隔线，内部建议放 CardFooterActions。</summary>
        public object? Footer
        {
            get => GetValue(FooterProperty);
            set => SetValue(FooterProperty, value);
        }

        #endregion

        private static void OnRegionPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is SettingsCard card && card.TitleText != null)
            {
                card.UpdateRegions();
            }
        }

        private void UpdateRegions()
        {
            bool hasTitle = !string.IsNullOrWhiteSpace(Title);
            bool hasHeaderExtra = HeaderExtra is not null;

            TitleText.Visibility = hasTitle ? Visibility.Visible : Visibility.Collapsed;
            HeaderExtraPresenter.Visibility = hasHeaderExtra ? Visibility.Visible : Visibility.Collapsed;
            HeaderRow.Visibility = hasTitle || hasHeaderExtra ? Visibility.Visible : Visibility.Collapsed;
            FooterRow.Visibility = Footer is not null ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
