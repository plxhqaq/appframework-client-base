using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 页面级切换容器（AntD 页面过渡）：Content 变更时新内容执行「淡入 + 8px 上移归位」，
    /// 时长取 MotionManager.LocalTimeSpan（0.2s）、EaseOutCubic（优先取 Themes/AntMotion.xaml 的共享缓动资源）。
    /// 性能红线：只动 Opacity/RenderTransform（GPU 友好），不触发布局；
    /// 动画延后到布局/首次渲染完成后才起播，否则重页面首次布局阻塞 UI 线程时动画时钟照走、首帧还没画完就结束，观感就是“卡一下直接出现”。
    /// 「动画效果」开关或系统关闭动画（MotionManager.ShouldAnimate=false）、内容为空时直接呈现静态终态。
    /// </summary>
    public class AnimatedContentControl : ContentControl
    {
        private const double SlideOffset = 8;

        private readonly TranslateTransform _translateTransform = new();
        private int _transitionVersion;
        private bool _loadedHookAttached;

        public AnimatedContentControl()
        {
            RenderTransform = _translateTransform;
        }

        protected override void OnContentChanged(object oldContent, object newContent)
        {
            base.OnContentChanged(oldContent, newContent);

            int version = ++_transitionVersion;
            ResetAnimations();

            if (newContent == null || !MotionManager.ShouldAnimate)
            {
                ResetToStatic();
                return;
            }

            // 布局前先落到入场初态，避免延后起播的这一两帧先以终态闪一下
            Opacity = 0;
            _translateTransform.Y = SlideOffset;

            if (IsLoaded)
            {
                ScheduleTransition(version, newContent);
                return;
            }

            if (!_loadedHookAttached)
            {
                _loadedHookAttached = true;
                Loaded += OnLoadedScheduleTransition;
            }
        }

        private void OnLoadedScheduleTransition(object sender, RoutedEventArgs e)
        {
            Loaded -= OnLoadedScheduleTransition;
            _loadedHookAttached = false;
            object? content = Content;
            if (content is not null)
            {
                ScheduleTransition(_transitionVersion, content);
            }
        }

        private void ScheduleTransition(int version, object content)
        {
            // Loaded 优先级晚于布局/数据绑定阶段：等新页面完成首次测量布局后再起播，确保有可见帧
            Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                if (version != _transitionVersion || !ReferenceEquals(Content, content))
                {
                    return;
                }

                TimeSpan duration = MotionManager.LocalTimeSpan;
                if (duration <= TimeSpan.Zero)
                {
                    ResetToStatic();
                    return;
                }

                IEasingFunction ease = TryFindResource("EaseOutCubic") as IEasingFunction
                                       ?? new CubicEase { EasingMode = EasingMode.EaseOut };

                // 基值先落终态，动画用 FillBehavior.Stop 从初态播到终态（结束回落基值，不锁死本地值）
                Opacity = 1;
                _translateTransform.Y = 0;
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, duration)
                {
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop
                });
                _translateTransform.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(SlideOffset, 0, duration)
                {
                    EasingFunction = ease,
                    FillBehavior = FillBehavior.Stop
                });
            }));
        }

        private void ResetAnimations()
        {
            BeginAnimation(OpacityProperty, null);
            _translateTransform.BeginAnimation(TranslateTransform.YProperty, null);
        }

        private void ResetToStatic()
        {
            ResetAnimations();
            Opacity = 1;
            _translateTransform.Y = 0;
        }
    }
}
