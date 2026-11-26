using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 自动截断 Tooltip 行为：挂在 TextBlock 上，仅当文字因宽度/高度不足而被裁切（截断/溢出）时，
    /// 才把完整文字填入其 ToolTip；文字完整可见时不弹，避免短文字也冒出冗余提示。
    /// 主要用于切换语言后标签/提示文字变长被截断的场景。
    /// </summary>
    /// <remarks>
    /// 用法：&lt;TextBlock controls:AutoTrimTooltipBehavior.Enable="True" ... /&gt;
    /// 判定方式：用 <see cref="FormattedText"/> 依当前字体度量实测——
    ///   · 不换行（TextWrapping=NoWrap）时比较单行原生宽度与 ActualWidth，并在截断时补 CharacterEllipsis；
    ///   · 换行（Wrap/WrapWithOverflow）时以 ActualWidth 约束排版后比较所需高度与 ActualHeight（垂直溢出）。
    /// 优先级保护：若 TextBlock 已由本地值/绑定显式设置了 ToolTip（非本行为所设），则完全不介入，
    ///             保护既有 ToolTip（如 &lt;TextBlock ToolTip="{Binding ...}"&gt;）。
    /// 性能：仅 Enable=true 的实例挂事件；重排/尺寸变化经 Dispatcher.Background 节流，避免逐帧重复度量。
    /// 适用边界：只处理纯文本（TextBlock.Text / 由 Text 绑定承载者）；由多 Run/Inlines 手工混排且 Text 为空者不处理。
    /// </remarks>
    public static class AutoTrimTooltipBehavior
    {
        /// <summary>置为 True 后，该 TextBlock 在文字被截断时自动显示完整内容 ToolTip。</summary>
        public static readonly DependencyProperty EnableProperty = DependencyProperty.RegisterAttached(
            "Enable", typeof(bool), typeof(AutoTrimTooltipBehavior),
            new PropertyMetadata(false, OnEnableChanged));

        public static void SetEnable(DependencyObject element, bool value) => element.SetValue(EnableProperty, value);

        public static bool GetEnable(DependencyObject element) => (bool)element.GetValue(EnableProperty);

        // 标记“当前 ToolTip 本地值是否由本行为写入”，用于区分外部已设 ToolTip（不覆盖）与自己上一次的写入（可更新/清除）。
        private static readonly DependencyPropertyKey ManagedToolTipPropertyKey = DependencyProperty.RegisterAttachedReadOnly(
            "ManagedToolTip", typeof(bool), typeof(AutoTrimTooltipBehavior), new PropertyMetadata(false));

        private static readonly DependencyProperty ManagedToolTipProperty = ManagedToolTipPropertyKey.DependencyProperty;

        private static void OnEnableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not TextBlock tb) { return; }

            if (Equals(e.NewValue, true))
            {
                // 幂等：已有控制器则复用，避免重复挂事件
                if (tb.GetValue(_controllerProperty) is not Controller controller)
                {
                    controller = new Controller(tb);
                    tb.SetValue(_controllerProperty, controller);
                }
                controller.Attach();
            }
            else
            {
                (tb.GetValue(_controllerProperty) as Controller)?.Detach();
            }
        }

        // 每个 TextBlock 的控制器实例存放处（非公开附加属性，仅用于持有订阅与节流状态）。
        private static readonly DependencyProperty _controllerProperty = DependencyProperty.RegisterAttached(
            "AutoTrimController", typeof(object), typeof(AutoTrimTooltipBehavior), new PropertyMetadata(null));

        /// <summary>
        /// 单实例控制器：集中管理事件订阅、节流与 ToolTip 写入/回收，Detach 时彻底清理，避免静态事件泄漏。
        /// </summary>
        private sealed class Controller
        {
            private readonly TextBlock _owner;
            private bool _pending;
            private bool _attached;

            public Controller(TextBlock owner) => _owner = owner;

            public void Attach()
            {
                if (_attached) { return; }
                _attached = true;

                _owner.SizeChanged += OnLayoutChanged;
                _owner.IsVisibleChanged += OnIsVisibleChanged;
                Hook(_owner, TextBlock.TextProperty);
                Hook(_owner, TextBlock.FontSizeProperty);
                Hook(_owner, TextBlock.FontFamilyProperty);
                Hook(_owner, TextBlock.FontWeightProperty);
                Hook(_owner, TextBlock.FontStyleProperty);
                Hook(_owner, TextBlock.FontStretchProperty);
                Hook(_owner, TextBlock.TextWrappingProperty);
                Hook(_owner, TextBlock.TextTrimmingProperty);

                RequestUpdate();
            }

            public void Detach()
            {
                if (!_attached) { return; }
                _attached = false;

                _owner.SizeChanged -= OnLayoutChanged;
                _owner.IsVisibleChanged -= OnIsVisibleChanged;
                Unhook(_owner, TextBlock.TextProperty);
                Unhook(_owner, TextBlock.FontSizeProperty);
                Unhook(_owner, TextBlock.FontFamilyProperty);
                Unhook(_owner, TextBlock.FontWeightProperty);
                Unhook(_owner, TextBlock.FontStyleProperty);
                Unhook(_owner, TextBlock.FontStretchProperty);
                Unhook(_owner, TextBlock.TextWrappingProperty);
                Unhook(_owner, TextBlock.TextTrimmingProperty);

                // 关闭行为时回收自己写过的 ToolTip，不留残留
                if (Equals(_owner.GetValue(ManagedToolTipProperty), true))
                {
                    _owner.ClearValue(ToolTipProperty);
                    // ManagedToolTip 是 RegisterAttachedReadOnly 派生的只读 DP，
                    // ClearValue(DependencyProperty) 会抛“已注册为只读…”，必须走 DependencyPropertyKey 重载。
                    _owner.ClearValue(ManagedToolTipPropertyKey);
                }
            }

            private void OnLayoutChanged(object? sender, SizeChangedEventArgs e) => RequestUpdate();

            private void OnIsVisibleChanged(object? sender, DependencyPropertyChangedEventArgs e)
            {
                if (Equals(e.NewValue, true)) { RequestUpdate(); }
            }

            private void Hook(DependencyObject target, DependencyProperty property)
                => DependencyPropertyDescriptor.FromProperty(property, target.GetType()).AddValueChanged(target, OnPropertyChanged);

            private void Unhook(DependencyObject target, DependencyProperty property)
                => DependencyPropertyDescriptor.FromProperty(property, target.GetType()).RemoveValueChanged(target, OnPropertyChanged);

            private void OnPropertyChanged(object? sender, EventArgs e) => RequestUpdate();

            /// <summary>Background 优先级节流：多次触发（尺寸/字体/文本连锁变化）合并为一次布局后的度量。</summary>
            private void RequestUpdate()
            {
                if (_pending) { return; }
                _pending = true;
                _owner.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                {
                    _pending = false;
                    if (_attached && _owner.IsVisible) { Update(); }
                }));
            }

            private void Update()
            {
                // 外部（本地值/绑定）已设 ToolTip 且非本行为写入 → 尊重之，绝不介入
                object? local = _owner.ReadLocalValue(ToolTipProperty);
                bool managed = Equals(_owner.GetValue(ManagedToolTipProperty), true);
                if (local != DependencyProperty.UnsetValue && !managed) { return; }

                bool truncated = IsTruncated(_owner);

                if (truncated)
                {
                    string full = _owner.Text ?? string.Empty;
                    // NoWrap 截断时补省略号观感（仅动本控件自身，不写外部样式）
                    if (_owner.TextWrapping == TextWrapping.NoWrap && _owner.TextTrimming == TextTrimming.None)
                    {
                        _owner.TextTrimming = TextTrimming.CharacterEllipsis;
                    }

                    if (!Equals(_owner.ToolTip, full))
                    {
                        _owner.SetValue(ManagedToolTipPropertyKey, true);
                        _owner.ToolTip = full;
                    }
                }
                else if (managed)
                {
                    _owner.ClearValue(ToolTipProperty);
                    // 同上：只读 DP 清除必须走 DependencyPropertyKey 重载，否则运行时抛 InvalidOperationException。
                    _owner.ClearValue(ManagedToolTipPropertyKey);
                }
            }
        }

        private static readonly DependencyProperty ToolTipProperty =
            FrameworkElement.ToolTipProperty;

        /// <summary>依当前字体度量实测文字是否被裁切（超出可用宽/高）。</summary>
        private static bool IsTruncated(TextBlock tb)
        {
            if (string.IsNullOrEmpty(tb.Text)) { return false; }
            // 尚未布局（宽/高为 0）时无从判定，等下一次 SizeChanged 再测
            if (tb.ActualWidth <= 0 || tb.ActualHeight <= 0) { return false; }

            double pixelsPerDip = VisualTreeHelper.GetDpi(tb).PixelsPerDip;
            var typeface = new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch);
            var formatted = new FormattedText(
                tb.Text, CultureInfo.CurrentUICulture, tb.FlowDirection,
                typeface, tb.FontSize, Brushes.Black, pixelsPerDip);

            if (tb.TextWrapping == TextWrapping.NoWrap)
            {
                // 0.5 容差：DPI 缩放后浮点宽度比较不可用 ==
                return formatted.Width > tb.ActualWidth + 0.5;
            }

            formatted.MaxTextWidth = Math.Max(1.0, tb.ActualWidth);
            return formatted.Height > tb.ActualHeight + 0.5;
        }
    }
}
