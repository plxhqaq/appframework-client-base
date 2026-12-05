using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AppFramework.Core.Internationalization;
using HandyControl.Controls;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 扫码输入控件：条码输入 + 确认/清空按钮 + 状态提示。
    /// 不接管扫码枪分发与校验流程，只统一输入区版式。布局规范见 docs/wpf-ui-layout-spec.md §4。
    /// </summary>
    public partial class ScanCodeControl : UserControl
    {
        public ScanCodeControl()
        {
            InitializeComponent();
            // 文案/占位符未显式提供时绑定语言键兜底，切换语言自动跟随；
            // 调用点一旦赋值，改用本地值并停止兜底绑定。
            SetLanguageBinding(SubmitButton, ContentControl.ContentProperty, "STV_Confirm");
            SetLanguageBinding(ClearButton, ContentControl.ContentProperty, "STV_ClearBarcode");
            SetLanguageBinding(CodeTextBox, InfoElement.PlaceholderProperty, "STV_ManualBarcode");
        }

        #region Text

        public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
            nameof(Text), typeof(string), typeof(ScanCodeControl),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));

        public string? Text
        {
            get => (string?)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        #endregion

        #region SubmitCommand / ClearCommand

        public static readonly DependencyProperty SubmitCommandProperty = DependencyProperty.Register(
            nameof(SubmitCommand), typeof(ICommand), typeof(ScanCodeControl), new PropertyMetadata(null));

        public ICommand? SubmitCommand
        {
            get => (ICommand?)GetValue(SubmitCommandProperty);
            set => SetValue(SubmitCommandProperty, value);
        }

        public static readonly DependencyProperty ClearCommandProperty = DependencyProperty.Register(
            nameof(ClearCommand), typeof(ICommand), typeof(ScanCodeControl), new PropertyMetadata(null));

        public ICommand? ClearCommand
        {
            get => (ICommand?)GetValue(ClearCommandProperty);
            set => SetValue(ClearCommandProperty, value);
        }

        #endregion

        #region SubmitContent / ClearContent / Placeholder

        public static readonly DependencyProperty SubmitContentProperty = DependencyProperty.Register(
            nameof(SubmitContent), typeof(object), typeof(ScanCodeControl),
            new PropertyMetadata(null, OnSubmitContentChanged));

        /// <summary>确认按钮文案；为空时用 CSV_Confirm 语言键。</summary>
        public object? SubmitContent
        {
            get => GetValue(SubmitContentProperty);
            set => SetValue(SubmitContentProperty, value);
        }

        public static readonly DependencyProperty ClearContentProperty = DependencyProperty.Register(
            nameof(ClearContent), typeof(object), typeof(ScanCodeControl),
            new PropertyMetadata(null, OnClearContentChanged));

        /// <summary>清空按钮文案；为空时用 STV_ClearBarcode 语言键。</summary>
        public object? ClearContent
        {
            get => GetValue(ClearContentProperty);
            set => SetValue(ClearContentProperty, value);
        }

        public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.Register(
            nameof(Placeholder), typeof(string), typeof(ScanCodeControl),
            new PropertyMetadata(null, OnPlaceholderChanged));

        /// <summary>输入框占位文案；为空时用 STV_ManualBarcode 语言键。</summary>
        public string? Placeholder
        {
            get => (string?)GetValue(PlaceholderProperty);
            set => SetValue(PlaceholderProperty, value);
        }

        #endregion

        #region StatusText / StatusBrush

        public static readonly DependencyProperty StatusTextProperty = DependencyProperty.Register(
            nameof(StatusText), typeof(string), typeof(ScanCodeControl), new PropertyMetadata(null));

        /// <summary>提示行文案；为空时整行收起。</summary>
        public string? StatusText
        {
            get => (string?)GetValue(StatusTextProperty);
            set => SetValue(StatusTextProperty, value);
        }

        public static readonly DependencyProperty StatusBrushProperty = DependencyProperty.Register(
            nameof(StatusBrush), typeof(Brush), typeof(ScanCodeControl),
            new PropertyMetadata(null, OnStatusBrushChanged));

        /// <summary>提示行颜色；为空时用次级文字色，失败态传 DangerBrush。</summary>
        public Brush? StatusBrush
        {
            get => (Brush?)GetValue(StatusBrushProperty);
            set => SetValue(StatusBrushProperty, value);
        }

        #endregion

        private static void OnStatusBrushChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (ScanCodeControl)d;
            // 空值清掉本地值，回到样式里的次级文字色触发器（换肤时仍跟随）
            if (e.NewValue is Brush brush)
            {
                control.StatusTextBlock.Foreground = brush;
            }
            else
            {
                control.StatusTextBlock.ClearValue(TextBlock.ForegroundProperty);
            }
        }

        private static void OnSubmitContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (ScanCodeControl)d;
            control.ApplyOverride(control.SubmitButton, ContentControl.ContentProperty, SubmitContentProperty, "STV_Confirm");
        }

        private static void OnClearContentChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (ScanCodeControl)d;
            control.ApplyOverride(control.ClearButton, ContentControl.ContentProperty, ClearContentProperty, "STV_ClearBarcode");
        }

        private static void OnPlaceholderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var control = (ScanCodeControl)d;
            control.ApplyOverride(control.CodeTextBox, InfoElement.PlaceholderProperty, PlaceholderProperty, "STV_ManualBarcode");
        }

        private void ApplyOverride(
            DependencyObject target, DependencyProperty property, DependencyProperty valueProperty, string languageKey)
        {
            object? value = GetValue(valueProperty);
            BindingOperations.ClearBinding(target, property);
            if (value is null || (value is string text && string.IsNullOrEmpty(text)))
            {
                SetLanguageBinding(target, property, languageKey);
            }
            else
            {
                target.SetValue(property, value);
            }
        }

        private static void SetLanguageBinding(DependencyObject target, DependencyProperty property, string languageKey)
        {
            var binding = new Binding($"[{languageKey}]")
            {
                Source = LanguageManager.Instance,
                Mode = BindingMode.OneWay,
            };
            BindingOperations.SetBinding(target, property, binding);
        }
    }
}
