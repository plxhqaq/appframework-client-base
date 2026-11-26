using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using AppFramework.Resources.StyleManager;
using ReactiveUI;

namespace AppFramework.UI.Controls
{
    /// <summary>
    /// 附加行为：把宿主按钮的「命令执行中忙碌」表现为整体透明度的平滑淡入淡出，而非禁用抖动。
    ///
    /// 动机（设备调试页手动按钮"点一下闪一下"的根因）：按钮若用 Command 绑定，ReactiveCommand 在
    /// 执行期会强制把 IsEnabled 置 false —— 既触发样式的瞬时变暗，又会重置 IsMouseOver 使 hover 淡入
    /// 淡出在命令结束后被重放一次，看起来就是"闪一下"。报警复位（内含 ~100ms PLC 脉冲）与自动/手动
    /// 切换等有状态按钮最明显。
    ///
    /// 做法：按钮改由代码 Click 转发 command.Execute()（不经 Command→IsEnabled 链，按钮全程保持可用、
    /// IsMouseOver 不被打断），本行为只订阅 <see cref="IReactiveCommand.CanExecute"/>（执行期为 false）
    /// 驱动 <see cref="UIElement.Opacity"/>：忙碌淡到 <see cref="DimOpacity"/>、空闲淡回 1.0。
    /// 只动 Opacity、不碰 IsEnabled → 无 hover 重放；动画时长取 MotionManager 档位，关闭动画时归零→瞬时。
    ///
    /// 订阅走 BCL <see cref="IObservable{T}.Subscribe(IObserver{T})"/>（不引 System.Reactive 扩展，遵循仓库约定）。
    /// </summary>
    public static class BusyFade
    {
        /// <summary>执行中淡到的整体透明度（保留可点击与内容可读，仅轻微提白）。</summary>
        private const double DimOpacity = 0.6;

        /// <summary>元素 → 当前 CanExecute 订阅句柄（弱表，元素回收即随之释放，无需显式清理集合）。</summary>
        private static readonly ConditionalWeakTable<DependencyObject, SubscriptionHandle> _handles = new();

        public static readonly DependencyProperty CommandProperty = DependencyProperty.RegisterAttached(
            "Command", typeof(ICommand), typeof(BusyFade), new PropertyMetadata(null, OnCommandChanged));

        public static void SetCommand(DependencyObject element, ICommand value) => element.SetValue(CommandProperty, value);

        public static ICommand GetCommand(DependencyObject element) => (ICommand)element.GetValue(CommandProperty);

        private static void OnCommandChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            // 换绑定时先退订旧的，避免叠加订阅
            if (_handles.TryGetValue(d, out SubscriptionHandle? old))
            {
                old.Dispose();
                _handles.Remove(d);
            }

            if (d is not FrameworkElement element)
            {
                return;
            }

            if (e.NewValue is not IReactiveCommand command)
            {
                element.BeginAnimation(UIElement.OpacityProperty, null);
                return;
            }

            var handle = new SubscriptionHandle(element, command.CanExecute.Subscribe(new CanExecuteObserver(element)));
            _handles.Add(d, handle);

            element.Unloaded += (_, _) =>
            {
                handle.Dispose();
                _handles.Remove(d);
            };
        }

        /// <summary>把 CanExecute 的变化编组到 UI 线程后驱动淡入淡出。</summary>
        private sealed class CanExecuteObserver : IObserver<bool>
        {
            private readonly FrameworkElement _element;

            public CanExecuteObserver(FrameworkElement element) => _element = element;

            public void OnNext(bool canExecute)
            {
                if (_element.Dispatcher.CheckAccess())
                {
                    Fade(_element, canExecute);
                }
                else
                {
                    _element.Dispatcher.BeginInvoke(new Action(() => Fade(_element, canExecute)));
                }
            }

            public void OnError(Exception error)
            {
            }

            public void OnCompleted()
            {
            }
        }

        private static void Fade(FrameworkElement element, bool canExecute)
        {
            double target = canExecute ? 1.0 : DimOpacity;
            var ease = element.TryFindResource("EaseOutCubic") as IEasingFunction
                       ?? new CubicEase { EasingMode = EasingMode.EaseOut };
            element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(target, MotionManager.MidDuration) { EasingFunction = ease });
        }

        /// <summary>持有订阅返回的 IDisposable 与元素，供退订/卸载时释放。</summary>
        private sealed class SubscriptionHandle : IDisposable
        {
            private IDisposable? _subscription;

            public SubscriptionHandle(UIElement element, IDisposable subscription)
            {
                Element = element;
                _subscription = subscription;
            }

            public UIElement Element { get; }

            public void Dispose()
            {
                Interlocked.Exchange(ref _subscription, null)?.Dispose();
                // 复位透明度，避免离开可视树后残留动画钉住 DimOpacity
                Element.BeginAnimation(UIElement.OpacityProperty, null);
            }
        }
    }
}
