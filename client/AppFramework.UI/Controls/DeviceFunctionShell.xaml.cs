using System.Windows;
using System.Windows.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 设备功能壳：标题/状态 + 可滚动内容 + 固定底部操作。
    /// 用于设备调试页内各功能块统一骨架。布局规范见 docs/wpf-ui-layout-spec.md §4。
    /// </summary>
    public partial class DeviceFunctionShell : UserControl
    {
        public DeviceFunctionShell()
        {
            InitializeComponent();
            Loaded += (_, _) => UpdateRegions();
        }

        #region Title

        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(string), typeof(DeviceFunctionShell),
            new PropertyMetadata(null, OnRegionPropertyChanged));

        public string? Title
        {
            get => (string?)GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        #endregion

        #region HeaderExtra

        public static readonly DependencyProperty HeaderExtraProperty = DependencyProperty.Register(
            nameof(HeaderExtra), typeof(object), typeof(DeviceFunctionShell),
            new PropertyMetadata(null, OnRegionPropertyChanged));

        /// <summary>标题右侧状态槽位（连接状态、设备名等）。</summary>
        public object? HeaderExtra
        {
            get => GetValue(HeaderExtraProperty);
            set => SetValue(HeaderExtraProperty, value);
        }

        #endregion

        #region Body

        public static readonly DependencyProperty BodyProperty = DependencyProperty.Register(
            nameof(Body), typeof(object), typeof(DeviceFunctionShell), new PropertyMetadata(null));

        /// <summary>
        /// 功能块正文（可滚动区）。UserControl 的 Content 已被外壳占用，正文必须放到该槽位。
        /// </summary>
        public object? Body
        {
            get => GetValue(BodyProperty);
            set => SetValue(BodyProperty, value);
        }

        #endregion

        #region BodyScrollable

        public static readonly DependencyProperty BodyScrollableProperty = DependencyProperty.Register(
            nameof(BodyScrollable), typeof(bool), typeof(DeviceFunctionShell), new PropertyMetadata(true));

        /// <summary>
        /// 正文是否由外壳提供纵向滚动（默认 true，适合表单类内容）。
        /// 正文自身需要撑满并独立滚动/虚拟化时设为 false。
        /// </summary>
        public bool BodyScrollable
        {
            get => (bool)GetValue(BodyScrollableProperty);
            set => SetValue(BodyScrollableProperty, value);
        }

        #endregion

        #region Footer

        public static readonly DependencyProperty FooterProperty = DependencyProperty.Register(
            nameof(Footer), typeof(object), typeof(DeviceFunctionShell),
            new PropertyMetadata(null, OnRegionPropertyChanged));

        /// <summary>底部操作区；为空时连同分隔线一起收起。</summary>
        public object? Footer
        {
            get => GetValue(FooterProperty);
            set => SetValue(FooterProperty, value);
        }

        #endregion

        private static void OnRegionPropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is DeviceFunctionShell shell && shell.TitleText != null)
            {
                shell.UpdateRegions();
            }
        }

        private void UpdateRegions()
        {
            bool hasTitle = !string.IsNullOrWhiteSpace(Title);
            bool hasHeaderExtra = HeaderExtra is not null;

            TitleText.Visibility = hasTitle ? Visibility.Visible : Visibility.Collapsed;
            HeaderRow.Visibility = hasTitle || hasHeaderExtra ? Visibility.Visible : Visibility.Collapsed;
            FooterRow.Visibility = Footer is not null ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
