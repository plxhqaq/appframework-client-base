using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 设置卡片容器（标题行 / 内容区 / 底部操作区）。外观统一取 SettingCardStyle，
    /// 页面不再自行拼 Border + 标题 + 分隔线的组合。布局规范见 docs/wpf-ui-layout-spec.md §4。
    /// </summary>
    public partial class SettingsCard : UserControl
    {
        private bool _isLoaded;

        public SettingsCard()
        {
            InitializeComponent();
            Loaded += (_, _) =>
            {
                _isLoaded = true;
                UpdateRegions();
            };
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

        #region IsCollapsible

        public static readonly DependencyProperty IsCollapsibleProperty = DependencyProperty.Register(
            nameof(IsCollapsible), typeof(bool), typeof(SettingsCard),
            new PropertyMetadata(false, OnRegionPropertyChanged));

        /// <summary>标题栏是否可点击折叠正文与底部操作区。</summary>
        public bool IsCollapsible
        {
            get => (bool)GetValue(IsCollapsibleProperty);
            set => SetValue(IsCollapsibleProperty, value);
        }

        #endregion

        #region IsExpanded

        public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
            nameof(IsExpanded), typeof(bool), typeof(SettingsCard),
            new PropertyMetadata(true, OnRegionPropertyChanged));

        /// <summary>可折叠卡片当前是否展开。</summary>
        public bool IsExpanded
        {
            get => (bool)GetValue(IsExpandedProperty);
            set => SetValue(IsExpandedProperty, value);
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

        private void OnHeaderClick(object sender, MouseButtonEventArgs e)
        {
            if (!IsCollapsible)
            {
                return;
            }
            IsExpanded = !IsExpanded;
            e.Handled = true;
        }

        private void UpdateRegions()
        {
            bool hasTitle = !string.IsNullOrWhiteSpace(Title);
            bool hasHeaderExtra = HeaderExtra is not null;
            bool collapsible = IsCollapsible;
            bool contentVisible = !collapsible || IsExpanded;

            CollapseGlyph.Visibility = collapsible ? Visibility.Visible : Visibility.Collapsed;
            UpdateCollapseArrow(collapsible && IsExpanded);
            HeaderRow.Cursor = collapsible ? Cursors.Hand : Cursors.Arrow;
            TitleText.Visibility = hasTitle ? Visibility.Visible : Visibility.Collapsed;
            HeaderExtraPresenter.Visibility = hasHeaderExtra ? Visibility.Visible : Visibility.Collapsed;
            HeaderRow.Visibility = hasTitle || hasHeaderExtra || collapsible ? Visibility.Visible : Visibility.Collapsed;
            BodyPresenter.Visibility = contentVisible && Body is not null ? Visibility.Visible : Visibility.Collapsed;
            FooterRow.Visibility = contentVisible && Footer is not null ? Visibility.Visible : Visibility.Collapsed;
            bool hasVisibleContent = contentVisible && (Body is not null || Footer is not null);
            HeaderRow.Margin = new Thickness(0, 0, 0, hasVisibleContent ? 10 : 0);
        }

        private void UpdateCollapseArrow(bool expanded)
        {
            double angle = expanded ? 90 : 0;
            if (_isLoaded && MotionManager.ShouldAnimate)
            {
                CollapseGlyphRotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(angle, MotionManager.LocalDuration)
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                });
            }
            else
            {
                CollapseGlyphRotation.BeginAnimation(RotateTransform.AngleProperty, null);
                CollapseGlyphRotation.Angle = angle;
            }
        }
    }
}
