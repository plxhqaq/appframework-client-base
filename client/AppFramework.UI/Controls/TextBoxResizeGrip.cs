using System.Windows;
using System.Windows.Controls.Primitives;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 文本框右下角把手：按住拖动改尺寸。
    /// 只改纵向——横向宽度归布局（列宽 / Stretch）管，拖把手不会把控件拖离它的栅格位置。
    /// 是否出现把手由附加属性 <see cref="IsEnabledProperty"/> 决定：样式 setter 写入，模板触发器据此显隐，
    /// 默认关闭，因此只读信息框可以复用同一套多行模板而不带把手。
    /// </summary>
    public static class TextBoxResizeGrip
    {
        /// <summary>把手要改尺寸的目标控件（模板内一律 TemplatedParent）。</summary>
        public static readonly DependencyProperty OwnerProperty = DependencyProperty.RegisterAttached(
            "Owner",
            typeof(FrameworkElement),
            typeof(TextBoxResizeGrip),
            new PropertyMetadata(null, OnOwnerChanged));

        /// <summary>该控件是否允许拖把手改高度。</summary>
        public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
            "IsEnabled",
            typeof(bool),
            typeof(TextBoxResizeGrip),
            new PropertyMetadata(false));

        public static void SetOwner(DependencyObject element, FrameworkElement value) => element.SetValue(OwnerProperty, value);

        public static FrameworkElement GetOwner(DependencyObject element) => (FrameworkElement)element.GetValue(OwnerProperty);

        public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

        public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

        private static void OnOwnerChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not Thumb grip)
            {
                return;
            }

            // 静态方法的委托按「方法 + 目标」相等，先减后加即可保证同一把手只挂一份
            grip.DragDelta -= OnDragDelta;
            grip.DragDelta += OnDragDelta;
        }

        private static void OnDragDelta(object sender, DragDeltaEventArgs e)
        {
            // 再看一道目标控件上的开关：模板里的把手始终存在（只是 Collapsed），
            // 防止绕过可见性直接送事件（自动化、其它模板入口）时改了不该改尺寸的框
            if (sender is not Thumb grip || GetOwner(grip) is not { } owner || !GetIsEnabled(owner))
            {
                return;
            }

            owner.Height = Clamp(ToLength(owner.Height, owner.ActualHeight) + e.VerticalChange, owner.MinHeight, owner.MaxHeight);
        }

        /// <summary>Auto / NaN / Infinity 都按「当前实际尺寸」起算，否则把手第一下就会跳到 0 或拖不动。</summary>
        private static double ToLength(double configured, double actual)
            => double.IsNaN(configured) || double.IsInfinity(configured) ? actual : configured;

        private static double Clamp(double value, double min, double max) => Math.Min(Math.Max(value, min), max);
    }
}
