using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Module;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>
    /// 待机轮询监控器（G5-4 拆分自 <see cref="StationOrchestrator"/> 的「待机轮询」职责）。
    ///
    /// C3 并行化改造（阶段 3）：各工位并行调用 <see cref="IStationRuntime.PollIdleAsync"/>，
    /// 使用 <c>SemaphoreSlim(2)</c> 保守限流。安全依据：
    /// - 各工位 PLC 客户端独立（不同连接，无交叉访问）；
    /// - <c>PollIdleAsync</c> 只读 PLC 采集标志并调用 <c>FireEventAsync</c>（投递到状态机内部队列，不阻塞）；
    /// - 状态机在各自独立线程上消费事件，不直接触发共享落库/总线操作。
    /// K4 竞争评估中的"采集卡总线锁/共享落库并发安全尚未经真机验证"主要针对状态执行体内部，
    /// 待机轮询层并不直接触及这些共享资源，故可安全并行。并发上限取 2（保守值）防止多工位同时发起大量 PLC 请求。
    ///
    /// 异常策略保持不变：<c>OperationCanceledException</c> 退出循环、<c>InvalidOperationException</c>
    /// （PLC 离线/状态机未就绪）降级忽略、其余异常记日志继续。
    /// </summary>
    internal sealed class StandbyPollMonitor
    {
        /// <summary>待机轮询间隔默认/下界/上界(ms)（G5-6：周期可配，越界钳制；默认与改造前常量一致）</summary>
        internal const int DefaultMs = 100;
        internal const int MinMs = 20;
        internal const int MaxMs = 5000;

        /// <summary>C3：按工位并行的并发上限（保守值，K4 共享资源尚未经真机全量验证）</summary>
        private const int StationParallelism = 2;

        private CancellationTokenSource? _cts;

        /// <summary>把配置读到的原始周期钳制到 [<see cref="MinMs"/>, <see cref="MaxMs"/>]（纯函数，越界回退安全区间）。</summary>
        internal static int ClampInterval(int rawMs) => Math.Clamp(rawMs, MinMs, MaxMs);

        /// <summary>是否已在运行（已启动则再次调用 <see cref="Start"/> 幂等忽略）。</summary>
        public bool IsRunning => _cts is not null;

        /// <summary>
        /// 启动待机轮询后台任务：空快照或已运行则忽略（与拆分前守卫一致）。
        /// </summary>
        /// <param name="monitors">运行时快照（工位列表在初始化后固定不变，由调用方捕获）</param>
        /// <param name="pollIntervalMs">已钳制的轮询间隔(ms)</param>
        public void Start(IReadOnlyList<IStationRuntime> monitors, int pollIntervalMs)
        {
            if (_cts is not null || monitors.Count == 0)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            CancellationToken token = _cts.Token;
            _ = Task.Run(async () =>
            {
                using var semaphore = new SemaphoreSlim(StationParallelism);
                while (!token.IsCancellationRequested)
                {
                    List<Task> tasks = [];
                    foreach (IStationRuntime runtime in monitors)
                    {
                        tasks.Add(PollStationAsync(runtime, semaphore, token));
                    }

                    if (tasks.Count > 0)
                    {
                        try
                        {
                            await Task.WhenAll(tasks).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            return;
                        }
                    }

                    try
                    {
                        await Task.Delay(pollIntervalMs, token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        return;
                    }
                }
            }, token);
        }

        /// <summary>
        /// 单工位待机轮询（由并发循环调用）：异常处理与原串行逻辑一致，
        /// <c>OperationCanceledException</c> 向外传播使 <c>Task.WhenAll</c> 退出循环。
        /// </summary>
        private static async Task PollStationAsync(
            IStationRuntime runtime, SemaphoreSlim semaphore, CancellationToken token)
        {
            await semaphore.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await runtime.PollIdleAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 向外传播：Task.WhenAll 感知取消，主循环随之退出
                throw;
            }
            catch (InvalidOperationException)
            {
                // PLC 离线/状态机未就绪：降级忽略，下轮重试
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {runtime.StationName} 待机轮询异常：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>停止并释放轮询任务的取消源（幂等；置空后再 Cancel/Dispose，与拆分前停止时序一致）。</summary>
        public void Stop()
        {
            CancellationTokenSource? cts = _cts;
            _cts = null;
            if (cts is not null)
            {
                cts.Cancel();
                cts.Dispose();
            }
        }
    }
}
