using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using AppFramework.Core.Internationalization;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.Primitives.Signals;

// 阶段 1（性能优化 A1）：开放 internal 测试缝 ExecuteOnDispatcher 给客户端测试工程，
// 用于在自建 STA Dispatcher 上验证"非 UI 线程调用不阻塞"的语义，无需拉起真实 Application。
[assembly: InternalsVisibleTo("AppFramework.Client.Tests")]

namespace AppFramework.Core.Share.ViewModels
{
    public class ViewModelBase : ReactiveObject
    {
        // 语言切换共享信号：静态单次订阅，全部 VM 实例复用同一流（单例 VM 无泄漏）
        private static readonly Signal<RxVoid> _languageChanged = new();

        static ViewModelBase()
        {
            LanguageManager.Instance.PropertyChanged += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "item[]")
                {
                    _languageChanged.OnNext(RxVoid.Default);
                }
            };
        }

        /// <summary>
        /// 语言切换信号流（不含初始值，使用侧按需 StartWith）
        /// </summary>
        protected static IObservable<RxVoid> LanguageChanged => _languageChanged;

        /// <summary>
        /// 在UI线程上执行指定的操作。
        /// </summary>
        /// <param name="action">要在UI线程上执行的操作</param>
        /// <remarks>
        /// 阶段 1（性能优化 A1）：非 UI 线程分支由 <c>Dispatcher.Invoke</c>（同步阻塞）改为
        /// <c>Dispatcher.BeginInvoke</c>（异步排队），消除后台线程→UI 线程同步阻塞的死锁风险与延迟。
        /// 全项目 55 处调用点已逐条审查，均为"设置属性 / 通知信号 / 集合追加 / fire-and-forget"模式，
        /// 无一处依赖 UI 已完成。若后续新增调用点确需同步等待结果，请改用
        /// <see cref="InvokeOnUIThreadAsync{T}(Func{T})"/> 并 await 其返回的 Task。
        /// </remarks>
        public static void ExecuteOnUIThread(Action action)
        {
            if (Application.Current == null) return;
            ExecuteOnDispatcher(Application.Current.Dispatcher, action);
        }

        // 阶段 1（性能优化 A1）：把"选哪个 Dispatcher + 同步/异步分支"的核心决策抽出来，
        // 便于测试用自建 Dispatcher 直接跑，而不必拉起真实 Application。
        // 语义与 ExecuteOnUIThread 完全一致：UI 线程原样内联；非 UI 线程 BeginInvoke 排队后立即返回。
        internal static void ExecuteOnDispatcher(Dispatcher dispatcher, Action action)
        {
            ArgumentNullException.ThrowIfNull(dispatcher);
            ArgumentNullException.ThrowIfNull(action);

            if (dispatcher.CheckAccess())
            {
                action.Invoke();
            }
            else
            {
                dispatcher.BeginInvoke(action);
            }
        }

        // G8-4（§4.9-5）：ExecuteOnUIThread 历史上用同步 Dispatcher.Invoke，从后台线程调用时
        // 若 UI 线程正阻塞等待同一后台线程即形成死锁。以下异步版本改为 Dispatcher.InvokeAsync
        // （把操作排入 UI 队列后立即返回，不阻塞后台线程），供"从后台线程 fire-and-forget
        // 回主线程刷新"的场景使用（如 ObserveState 回调、非 UI 线程触发的属性 setter）。
        // 阶段 1（A1）已把 ExecuteOnUIThread 的同步 Invoke 改为 BeginInvoke，二者行为一致；
        // 本方法保留是为了给调用方一个可 await 的 Task，需要"等 UI 更新完成再继续"时用这个。

        /// <summary>
        /// 异步在UI线程上执行指定的操作（后台线程调用不阻塞、不死锁）。已完成时返回已完成的 Task。
        /// </summary>
        public static Task ExecuteOnUIThreadAsync(Action action)
        {
            if (Application.Current == null) return Task.CompletedTask;

            var dispatcher = Application.Current.Dispatcher;
            if (dispatcher.CheckAccess())
            {
                action.Invoke();
                return Task.CompletedTask;
            }

            return dispatcher.InvokeAsync(action).Task;
        }

        /// <summary>
        /// 异步在UI线程上求值并返回结果（后台线程调用不阻塞、不死锁）。
        /// </summary>
        public static Task<T> InvokeOnUIThreadAsync<T>(Func<T> func)
        {
            if (Application.Current == null) return Task.FromResult(func());

            var dispatcher = Application.Current.Dispatcher;
            if (dispatcher.CheckAccess())
                return Task.FromResult(func());

            return dispatcher.InvokeAsync(func).Task;
        }
    }
}
