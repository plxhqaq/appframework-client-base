using System.Threading.Channels;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Models;

namespace AppFramework.Hardware.DataAcquisition.EventBus
{
    /// <summary>
    /// <see cref="IDataEventBus{T}"/> 的订阅侧采样扩展（只取当下最新值）。
    /// </summary>
    /// <remarks>
    /// ⚠️ **适用范围硬约束（见 <c>docs/performance-optimization/direction-a-ui-responsiveness.md</c> §A2 策略修订）**：
    /// <para>
    /// 本扩展在窗口内丢弃除最新一条之外的所有记录——适用于且仅适用于
    /// "只关心最新值"的场景（设备状态灯、仪表盘瞬时读数、无审计需求的计数等）。
    /// </para>
    /// <para>
    /// **禁止用于**采集主数据流与图表回填路径：
    /// 1) 主页实时曲线 <c>IStationRuntime.GetLiveCurves()</c> → <c>Chart.SetCurve(xs, ys)</c> 的喂入；
    /// 2) 采集器→数据链上游→统计/审计/复现/截图等任何要求"每条必达"的消费；
    /// 3) 状态机取图前会喂入 ScottPlot Plot 内部的曲线数据。
    /// 这些路径节流会导致采样点丢失、实时图像无法还原，以及持久化截图与实际数据不一致。
    /// </para>
    /// <para>
    /// 阶段 1（性能优化 A2 探测期产物）：保留为"只关心最新值"场景的可选原语，未在主链路接入。
    /// UI 高频数据保护默认走视图侧合批（如 <c>ScottPlotChartControl</c> 的 <c>QueueRender</c> + <c>DispatcherTimer</c>），
    /// 数据侧保持全量入模型。
    /// </para>
    /// <para>
    /// 实现层面：与 Rx 的 <c>.Sample(window)</c> 语义一致（窗口末取最新值），但项目已迁到 ReactiveUI 24 Primitives
    /// 且 EventBus 本体是 <see cref="System.Threading.Channels.Channel{T}"/>，故不引入 System.Reactive，
    /// 直接以 <see cref="PeriodicTimer"/> 实现。若需"每条必达"直接用
    /// <see cref="IDataEventBus{T}.Subscribe(Action{DataCollectorRecord{T}})"/>。
    /// </para>
    /// </remarks>
    public static class DataEventBusThrottleExtensions
    {
        /// <summary>
        /// 以固定时间窗采样订阅：窗口末把"最新一条"投递给 <paramref name="onSample"/>。
        /// 回调在 <see cref="ThreadPool"/> 线程执行，UI 消费方需自行切回 Dispatcher。
        /// </summary>
        /// <typeparam name="T">数据类型</typeparam>
        /// <param name="bus">目标总线</param>
        /// <param name="window">采样窗口（例如 33ms ≈ 30Hz 上限）</param>
        /// <param name="onSample">窗口末的回调；参数为该窗口内最后一条到达的记录（若无则为不调用）</param>
        /// <returns>订阅令牌；<c>Dispose()</c> 会同时停采样定时器并退订 EventBus 本体</returns>
        public static IDisposable SubscribeSampled<T>(
            this IDataEventBus<T> bus,
            TimeSpan window,
            Action<DataCollectorRecord<T>> onSample)
        {
            ArgumentNullException.ThrowIfNull(bus);
            ArgumentNullException.ThrowIfNull(onSample);
            if (window <= TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(window), "采样窗口必须为正");
            }

            var sink = new SampledSink<T>(window, onSample);
            var subscription = bus.Subscribe(record => sink.Enqueue(record));
            return new CompositeDisposable(subscription, sink);
        }

        /// <summary>
        /// 把"订阅令牌 + 采样 sink"合成一个 Dispose：任一失败不影响另一个执行。
        /// </summary>
        private sealed class CompositeDisposable : IDisposable
        {
            private IDisposable? _a;
            private IDisposable? _b;
            private readonly object _gate = new();

            public CompositeDisposable(IDisposable a, IDisposable b)
            {
                _a = a;
                _b = b;
            }

            public void Dispose()
            {
                IDisposable? a, b;
                lock (_gate)
                {
                    a = _a; _a = null;
                    b = _b; _b = null;
                }
                a?.Dispose();
                b?.Dispose();
            }
        }

        /// <summary>
        /// "每窗口只投递最新一条"的 sink：Enqueue 侧只做原子替换，PeriodicTimer 侧取出并回调。
        /// </summary>
        private sealed class SampledSink<T> : IDisposable
        {
            private DataCollectorRecord<T>? _latest;
            private readonly PeriodicTimer _timer;
            private readonly Action<DataCollectorRecord<T>> _onSample;
            private readonly Task _loop;
            private readonly CancellationTokenSource _cts = new();
            private int _disposed;

            public SampledSink(TimeSpan window, Action<DataCollectorRecord<T>> onSample)
            {
                _onSample = onSample;
                _timer = new PeriodicTimer(window);
                _loop = Task.Run(RunAsync);
            }

            /// <summary>订阅回调侧：只更新最新槽，不做任何耗时操作。</summary>
            public void Enqueue(DataCollectorRecord<T> record)
            {
                // Interlocked.Exchange 保证并发下只有一个能"占位"，且旧的会被丢弃——正合采样语义。
                Interlocked.Exchange(ref _latest, record);
            }

            private async Task RunAsync()
            {
                try
                {
                    while (await _timer.WaitForNextTickAsync(_cts.Token).ConfigureAwait(false))
                    {
                        // 原子取出并清空：保证同一条记录不会被两个 tick 都看到
                        var snapshot = Interlocked.Exchange(ref _latest, null);
                        if (snapshot is not null)
                        {
                            try
                            {
                                _onSample(snapshot);
                            }
                            catch
                            {
                                // 采样回调抛异常不得拖垮定时循环；上层若要感知应自行 try/catch
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    // 正常退出路径
                }
                catch (ObjectDisposedException)
                {
                    // Dispose 竞态下的 PeriodicTimer 已释放
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                try
                {
                    _cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                    // 已被 Dispose
                }

                _timer.Dispose();

                // 采样循环是后台 Task，Dispose 不强制等待它结束——_cts 已取消，Wait 抛 OperationCanceled 自然退出。
                try
                {
                    _loop.Wait(TimeSpan.FromSeconds(1));
                }
                catch (AggregateException)
                {
                    // 忽略：取消路径下的正常异常
                }

                _cts.Dispose();
            }
        }
    }
}
