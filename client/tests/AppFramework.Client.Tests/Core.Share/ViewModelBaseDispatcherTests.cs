// ============================================================================
//  文件：ViewModelBaseDispatcherTests.cs
//  说明：阶段 1（性能优化 A1）——守护 ViewModelBase.ExecuteOnDispatcher 的
//        "非 UI 线程调用不阻塞、异步排队到 UI 线程"语义。
//        改造前：Dispatcher.Invoke（同步阻塞），后台线程调用会等 UI 线程空闲。
//        改造后：Dispatcher.BeginInvoke（异步排队），后台线程立即返回。
//        测试直接在自建 STA Dispatcher 上跑，不依赖 Application.Current。
// ============================================================================

using System.Diagnostics;
using System.Windows.Threading;
using AppFramework.Core.Share.ViewModels;

namespace AppFramework.Client.Tests.Core.Share;

public sealed class ViewModelBaseDispatcherTests
{
    /// <summary>
    /// 起一个 STA 线程 + Dispatcher + 消息泵，把 Dispatcher 交给 <paramref name="testBody"/> 使用；
    /// testBody 返回后关闭消息泵并 Join 线程。所有需要"真 Dispatcher"的用例都通过它跑，
    /// 避免在每个测试里重复样板代码。
    /// </summary>
    private static void WithStaDispatcher(Action<Dispatcher> testBody)
    {
        ArgumentNullException.ThrowIfNull(testBody);

        Dispatcher? dispatcher = null;
        var dispatcherReady = new ManualResetEventSlim(false);

        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            dispatcherReady.Set();

            // 消息泵：Dispatcher.Run 会推送一个无限 frame，直到 BeginInvokeShutdown/InvokeShutdown 才退出。
            // 早期版本用 DispatcherFrame + ManualResetEventSlim.Wait，Wait 会阻塞消息泵启动，
            // 导致 BeginInvoke 排队的 action 永远得不到调度（测试超时）。
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();

        try
        {
            Assert.True(dispatcherReady.Wait(TimeSpan.FromSeconds(5)),
                "STA 线程未在超时内准备好 Dispatcher");
            testBody(dispatcher!);
        }
        finally
        {
            // BeginInvokeShutdown 让消息泵自然退出；Join 加超时防止测试挂死
            dispatcher?.BeginInvokeShutdown(DispatcherPriority.Background);
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void ExecuteOnDispatcher_FromNonUiThread_ReturnsImmediately()
    {
        // 阶段 1 A1 核心断言：非 UI 线程调用不阻塞（旧同步版本会等到 UI 线程调度完成才返回）。
        WithStaDispatcher(dispatcher =>
        {
            var actionRan = new ManualResetEventSlim(false);
            // 在 UI 线程上排一个"故意阻塞 300ms"的活儿，占住消息泵
            dispatcher.BeginInvoke(new Action(() => Thread.Sleep(300)));

            // 主测试线程（非 UI 线程）此时调用：BeginInvoke 语义下应立即返回，不等那 300ms
            var sw = Stopwatch.StartNew();
            ViewModelBase.ExecuteOnDispatcher(dispatcher, () => actionRan.Set());
            sw.Stop();

            Assert.True(sw.ElapsedMilliseconds < 50,
                $"ExecuteOnDispatcher 从非 UI 线程调用应在 50ms 内返回（BeginInvoke 语义），实测 {sw.ElapsedMilliseconds}ms");

            // 等到 UI 线程把阻塞活儿做完，我们的 action 也应被执行
            Assert.True(actionRan.Wait(TimeSpan.FromSeconds(2)),
                "action 应在 UI 线程空闲后被 BeginInvoke 排队执行");
        });
    }

    [Fact]
    public void ExecuteOnDispatcher_ActionRunsOnDispatcherThread()
    {
        // 语义断言：action 一定跑在 Dispatcher 所属线程，不能跑在调用方线程。
        WithStaDispatcher(dispatcher =>
        {
            int? observedThreadId = null;
            var uiThreadId = dispatcher.Thread.ManagedThreadId;
            var done = new ManualResetEventSlim(false);

            ViewModelBase.ExecuteOnDispatcher(dispatcher, () =>
            {
                observedThreadId = Thread.CurrentThread.ManagedThreadId;
                done.Set();
            });

            Assert.True(done.Wait(TimeSpan.FromSeconds(2)), "action 未在超时内被调度执行");
            Assert.Equal(uiThreadId, observedThreadId);
            Assert.NotEqual(Thread.CurrentThread.ManagedThreadId, observedThreadId);
        });
    }

    [Fact]
    public void ExecuteOnDispatcher_FromUiThread_RunsInlineSynchronously()
    {
        // UI 线程分支：CheckAccess=true，action 应原样内联执行，返回时已完成。
        WithStaDispatcher(dispatcher =>
        {
            var ranBeforeReturn = false;
            var uiWork = new ManualResetEventSlim(false);

            // 把测试主体本身调度到 UI 线程上跑，模拟"UI 线程调用 ExecuteOnDispatcher"
            dispatcher.BeginInvoke(new Action(() =>
            {
                ViewModelBase.ExecuteOnDispatcher(dispatcher, () => ranBeforeReturn = true);
                // 内联执行：调用返回时 action 已完成
                uiWork.Set();
            }));

            Assert.True(uiWork.Wait(TimeSpan.FromSeconds(2)), "UI 线程工作未在超时内完成");
            Assert.True(ranBeforeReturn, "UI 线程分支应内联同步执行，而非排队");
        });
    }

    [Fact]
    public void ExecuteOnDispatcher_NullDispatcher_Throws()
    {
        Assert.Throws<ArgumentNullException>(
            () => ViewModelBase.ExecuteOnDispatcher(null!, () => { }));
    }

    [Fact]
    public void ExecuteOnDispatcher_NullAction_Throws()
    {
        WithStaDispatcher(dispatcher =>
        {
            Assert.Throws<ArgumentNullException>(
                () => ViewModelBase.ExecuteOnDispatcher(dispatcher, null!));
        });
    }
}
