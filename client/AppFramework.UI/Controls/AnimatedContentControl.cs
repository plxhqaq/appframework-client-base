using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 页面级切换容器（AntD 页面过渡）：Content 变更时新内容执行「淡入 + 8px 上移归位」，
    /// 时长 0.2s、EaseOutCubic（优先取 Themes/AntMotion.xaml 的共享缓动资源）。
    /// 性能红线：只动 Opacity/RenderTransform（GPU 友好），不触发布局；
    /// 「动画效果」开关或系统关闭动画（MotionManager.ShouldAnimate=false）、内容为空时直接呈现静态终态。
    /// </summary>
    public class AnimatedContentControl : ContentControl
    {
        private static readonly TimeSpan TransitionDuration = TimeSpan.FromSeconds(0.2);

        private readonly TranslateTransform _translateTransform = new();

        public AnimatedContentControl()
        {
            RenderTransform = _translateTransform;
        }

        protected override void OnContentChanged(object oldContent, object newContent)
        {
            base.OnContentChanged(oldContent, newContent);

            if (newContent == null || !MotionManager.ShouldAnimate)
            {
                // 无动画路径：清除残留动画并复位到静态终态
                BeginAnimation(OpacityProperty, null);
                _translateTransform.BeginAnimation(TranslateTransform.YProperty, null);
                Opacity = 1;
                _translateTransform.Y = 0;
                return;
            }

            var ease = TryFindResource("EaseOutCubic") as IEasingFunction
                       ?? new CubicEase { EasingMode = EasingMode.EaseOut };

            BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TransitionDuration) { EasingFunction = ease });
            _translateTransform.BeginAnimation(
                TranslateTransform.YProperty,
                new DoubleAnimation(8, 0, TransitionDuration) { EasingFunction = ease });
        }
    }
}
