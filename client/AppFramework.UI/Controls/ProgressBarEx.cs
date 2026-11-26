using System.Windows;

namespace AppFramework.UI.Controls
{
    /// <summary>条形进度条百分比文字的显示位置（同一时刻只有一处显示，见 <see cref="ProgressBarEx"/>）。</summary>
    public enum ProgressPercentMode
    {
        /// <summary>不显示百分比（默认值，保持历史观感：条体干净、说明文字由视图自绘）。</summary>
        None,
        /// <summary>条内居中：适合与按钮等高的厚条；文字按填充是否过半自动选反白/正色，保证对比度。</summary>
        Center,
        /// <summary>条外右侧：适合细条，不侵占条内空间，也无需考虑反色。</summary>
        Right,
    }

    /// <summary>
    /// ProgressBar 的模板附加属性宿主。
    ///
    /// 为什么要附加属性而不是直接在全局样式里画文字：条形进度模板（Themes/Controls/AntProgress.xaml）
    /// 是隐式样式，全应用共用一套；百分比文字在 12px 细条上会被裁且与主色填充撞色，因此按使用方
    /// 逐控件开启，且「居中」与「右侧」由模式互斥 ⇒ 任一时刻只有一处显示。
    /// </summary>
    public static class ProgressBarEx
    {
        public static readonly DependencyProperty PercentModeProperty = DependencyProperty.RegisterAttached(
            "PercentMode", typeof(ProgressPercentMode), typeof(ProgressBarEx),
            new PropertyMetadata(ProgressPercentMode.None));

        /// <summary>百分比文字显示位置（默认 <see cref="ProgressPercentMode.None"/>）。</summary>
        public static void SetPercentMode(DependencyObject element, ProgressPercentMode value)
        {
            element.SetValue(PercentModeProperty, value);
        }

        public static ProgressPercentMode GetPercentMode(DependencyObject element)
        {
            return (ProgressPercentMode)element.GetValue(PercentModeProperty);
        }
    }
}
