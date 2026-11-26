using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AppFramework.Resources.StyleManager;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 浮层/抽屉的开合动画容器：把「打开即显示、关闭即消失」的浮层包进来，开合两侧都能播动画。
    ///
    /// 解决的问题：Visibility 直接绑布尔时，关闭是在同一帧切到 Collapsed 的，
    /// 而 Collapsed 元素不参与渲染，挂在它身上的退场动画根本无从显示；
    /// 各页面自己用样式触发器补退场，就得每处重复一段「Visibility 关键帧压住折叠时机」的写法，
    /// 漏一处就退回「啪地一下消失」。
    ///
    /// 分工（与页面里既有的浮层观感一致）：
    ///   · 本体只淡入淡出，不做位移 —— 本控件继承自 Border，遮罩底色直接写在它身上（Background），
    ///     遮罩平移会在页面边缘露出没盖住的缝隙，故位移不给它；
    ///   · 子元素（弹窗卡片 / 抽屉面板）做 8px 纵向位移归位，两层动画同时长，构成「淡入 + 上浮」观感。
    /// 只动 Opacity 与 RenderTransform，不触发布局。
    ///
    /// 关闭时序：先立即撤掉命中测试与 Tab 进入（退场期间不许误点已经“关掉”的表单），
    /// 动画跑完的回调里才置 Collapsed 并复位透明度/位移，等下一次打开从头重放。
    /// 关动画总闸或系统关闭动画（<see cref="MotionManager.ShouldAnimate"/>=false）时时长归零、当帧落终态；
    /// 代码动画不像页面级 XAML 故事板那样受样式封印限制，开关翻转即时生效。
    /// </summary>
    public class OverlayTransitionHost : Border
    {
        /// <summary>子元素位移量（与 MotionManager 注释里的「8px 上移归位」口径一致）</summary>
        private const double SlideOffset = 8;

        /// <summary>是否打开：false 时本体处于 Collapsed（不占布局、不可点、不可 Tab 进入）</summary>
        public static readonly DependencyProperty IsOpenProperty = DependencyProperty.Register(
            nameof(IsOpen), typeof(bool), typeof(OverlayTransitionHost),
            new PropertyMetadata(false, OnIsOpenChanged));

        /// <summary>是否打开（由页面绑到浮层自己的开合布尔上）</summary>
        public bool IsOpen
        {
            get => (bool)GetValue(IsOpenProperty);
            set => SetValue(IsOpenProperty, value);
        }

        public OverlayTransitionHost()
        {
            // 构造期先落到关闭终态：绑定把 IsOpen 判为 false 时不会有变更回调，折叠只能在这里给
            ApplyPresented(open: false, animate: false);
        }

        private static void OnIsOpenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((OverlayTransitionHost)d).ApplyPresented(e.NewValue is bool open && open, animate: true);
        }

        /// <summary>
        /// 落到 open 对应的终态：animate=false 当帧落位；animate=true 播对应方向的动画，
        /// 关闭侧在动画结束的回调里才折叠（折叠早于动画就是现在要修的毛病）。
        /// </summary>
        private void ApplyPresented(bool open, bool animate)
        {
            TimeSpan duration = animate && MotionManager.ShouldAnimate ? MotionManager.LocalTimeSpan : TimeSpan.Zero;

            IsHitTestVisible = open;
            KeyboardNavigation.SetTabNavigation(this, open ? KeyboardNavigationMode.Continue : KeyboardNavigationMode.None);

            TranslateTransform? slide = ResolveChildSlide();

            if (duration == TimeSpan.Zero)
            {
                StopChildAnimation(slide);
                BeginAnimation(OpacityProperty, null);
                // 本体透明度恒留 1：显隐由 Visibility 承担，淡入动画每次从 0 起算
                Opacity = 1;
                if (slide is not null)
                {
                    slide.Y = 0;
                }
                Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                return;
            }

            if (open)
            {
                Visibility = Visibility.Visible;
                Opacity = 0;
                if (slide is not null)
                {
                    slide.Y = SlideOffset;
                    slide.BeginAnimation(TranslateTransform.YProperty,
                        new DoubleAnimation(SlideOffset, 0, new Duration(duration))
                        { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                }
                BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(duration))
                { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
                return;
            }

            if (slide is not null)
            {
                slide.BeginAnimation(TranslateTransform.YProperty,
                    new DoubleAnimation(0, SlideOffset, new Duration(duration))
                    { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } });
            }

            // 淡出从当前透明度起：关闭动画进行中又被打开、随后再关闭时不会先跳回 1
            DoubleAnimation fadeOut = new(Opacity, 0, new Duration(duration))
            { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn } };
            fadeOut.Completed += (_, _) =>
            {
                if (IsOpen)
                {
                    return; // 退场期间被重新打开：打开态已由那一次动画接管，这里不动任何东西
                }
                StopChildAnimation(slide);
                BeginAnimation(OpacityProperty, null);
                Opacity = 1;
                Visibility = Visibility.Collapsed;
            };
            BeginAnimation(OpacityProperty, fadeOut);
        }

        /// <summary>
        /// 取子元素身上的位移变换用来做「卡片上浮/下沉」：已带 TranslateTransform 就复用，
        /// 完全没挂变换就地补一个（使用处不必为动画额外写 RenderTransform）；
        /// 挂的是别的变换（缩放/旋转）时不抢它，只播淡入淡出，免得改变使用处的既有视觉。
        /// </summary>
        private TranslateTransform? ResolveChildSlide()
        {
            switch (Child)
            {
                case UIElement { RenderTransform: TranslateTransform existing }:
                    return existing;
                case UIElement { RenderTransform: null } element:
                    TranslateTransform created = new();
                    element.RenderTransform = created;
                    return created;
                default:
                    return null;
            }
        }

        /// <summary>停掉子元素位移动画并交还本地值（动画持有期间本地赋值不生效）</summary>
        private static void StopChildAnimation(TranslateTransform? slide)
        {
            slide?.BeginAnimation(TranslateTransform.YProperty, null);
        }
    }
}
