// ============================================================================
//  文件：HardwareAlarmMonitorService.cs
//  说明：硬件报警检测后台服务（DI 单例）。C2 并行化（阶段 3）后为三阶段巡检：
//        按工位并行读取报警位（同工位内串行，SemaphoreSlim 限流）→ 汇总快照 →
//        单线程顺序状态更新，遍历时对实现了 IHardwareAlarmProvider 者按其声明的监视点周期读取
//        PLC 位，按监视点自带的触发方式判定：边沿型只在状态翻转时上报/清除，
//        电平型（如急停）在成立期间每轮重报以续期卡片（表现层按 Key 去重，不会堆叠）。
//        与 AppMessage 门面同源的架构护栏：Core/Hardware/Orchestration 不引用 AppFramework.UI。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module;

namespace AppFramework.Orchestration.Hardware
{
    /// <summary>硬件报警事件参数（携带来源工位与监视点）。</summary>
    public sealed class HardwareAlarmEventArgs : EventArgs
    {
        public HardwareAlarmEventArgs(string stationName, HardwareAlarmPoint point)
        {
            StationName = stationName;
            Point = point;
        }

        /// <summary>来源工位名</summary>
        public string StationName { get; }

        /// <summary>触发的监视点（含 Key/等级/展示文本）</summary>
        public HardwareAlarmPoint Point { get; }
    }

    /// <summary>
    /// 硬件报警检测服务实现。固定间隔轮询（C2 阶段 3：报警位按工位并行读，
    /// 边沿/电平判定与状态写在汇总阶段单线程执行，报警态变化仅由状态更新阶段产出）；
    /// 工位无 PLC / 未连接时静默降级（复位该工位报警态，重连后若仍报警会重新触发一次）。
    /// </summary>
    public sealed class HardwareAlarmMonitorService : IDisposable
    {
        /// <summary>节奏参数（轮询间隔/并发上限/单点超时），来自 <see cref="HardwareWatchdogSettings"/>（阶段 4 D3）</summary>
        private readonly HardwareWatchdogSettings _watchdog;

        private readonly IStationRuntimeProvider _runtimeProvider;
        private readonly object _stateLock = new();

        /// <summary>边沿/电平状态表：key = 工位名 + '|' + 报警 Key → 上一轮是否处于报警态（已按触发方式取反后的结论）</summary>
        private readonly Dictionary<string, bool> _lastStates = new(StringComparer.Ordinal);

        /// <summary>诊断去重集：每报警位首次读到值时记一次原始值（现场据此区分"读不到线圈"与"没触发逻辑"），不影响判活/触发</summary>
        private readonly HashSet<string> _diagnosticLogged = new(StringComparer.Ordinal);

        private CancellationTokenSource? _cts;
        private bool _disposed;

        /// <param name="runtimeProvider">工位运行时枚举视图（复用编排层已装配的运行时字典与 PLC 绑定）</param>
        /// <param name="configManager">配置管理器（读硬件看门狗调参）；传 <c>null</c> = 无容器/单元测试场景，取默认值</param>
        public HardwareAlarmMonitorService(IStationRuntimeProvider runtimeProvider, IConfigManager? configManager = null)
        {
            _runtimeProvider = runtimeProvider ?? throw new ArgumentNullException(nameof(runtimeProvider));
            // 阶段 4 D3：节奏参数只在构造时读一次，改 HardwareWatchdog.json 后重启应用生效
            _watchdog = configManager?.Get<HardwareWatchdogSettings>() ?? new HardwareWatchdogSettings();
        }

        /// <summary>报警成立（边沿型为上升沿；电平型每轮重报）；宿主据此在右下角弹出/续期分级报警。</summary>
        public event EventHandler<HardwareAlarmEventArgs>? AlarmRaised;

        /// <summary>报警条件清除（电平型为失电、边沿型为相反沿）；宿主据此收掉对应卡片。</summary>
        public event EventHandler<HardwareAlarmEventArgs>? AlarmCleared;

        /// <summary>启动后台轮询（幂等；在工位装配、PLC 连接完成后调用）。</summary>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cts is not null)
            {
                return;
            }

            _cts = new CancellationTokenSource();
            _ = Task.Run(() => RunLoopAsync(_cts.Token), CancellationToken.None);
            AppLogger.Info("硬件报警检测服务已启动", "Alarm", category: LogCategory.Device);
        }

        private async Task RunLoopAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_watchdog.AlarmPollIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                try
                {
                    await PollOnceAsync(token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"硬件报警检测循环异常：{ex.Message}", ex, "Alarm", category: LogCategory.Device);
                }
            }
        }

        /// <summary>
        /// 一轮报警摘要（按工位并行读取后的结果快照，供单线程汇总判定）。
        /// </summary>
        private sealed record StationAlarmSnapshot(
            string StationName,
            List<(HardwareAlarmPoint Point, bool Raw)> Readings);
        
        private async Task PollOnceAsync(CancellationToken token)
        {
            // 阶段 1：按工位并行读取报警位（各工位独立 PLC 连接，可安全并发）
            using var semaphore = new SemaphoreSlim(_watchdog.AlarmStationParallelism);
            List<Task<StationAlarmSnapshot?>> readTasks = [];
        
            foreach (IStationRuntime runtime in _runtimeProvider.Runtimes)
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }
        
                if (runtime is not IHardwareAlarmProvider provider)
                {
                    continue;
                }
        
                IReadOnlyList<HardwareAlarmPoint> points = provider.GetHardwareAlarmPoints();
                if (points.Count == 0)
                {
                    continue;
                }
        
                IPlcClient? plc = runtime.PlcClient;
                if (plc is null || !plc.IsConnected)
                {
                    // 未连接：复位该工位全部报警态，避免重连后同一条报警被当作"持续中"而漏报
                    ResetStation(runtime.StationName, points);
                    continue;
                }
        
                readTasks.Add(ReadStationAlarmBitsAsync(runtime.StationName, points, plc, semaphore, _watchdog.AlarmBitReadTimeoutMs, token));
            }
        
            if (readTasks.Count == 0)
            {
                return;
            }
        
            // 阶段 2：等待全部并行读取完成
            StationAlarmSnapshot?[] snapshots = await Task.WhenAll(readTasks).ConfigureAwait(false);
        
            // 阶段 3：单线程顺序汇总判定（边沿检测依赖上一轮状态，必须在同一线程更新）
            foreach (StationAlarmSnapshot? snap in snapshots)
            {
                if (snap is not null)
                {
                    ProcessAlarmSnapshot(snap);
                }
            }
        }
        
        /// <summary>
        /// 读单个工位的报警位（同一工位内各地址仍串行，因共享同一 PLC 连接）。
        /// 各工位间由外部 SemaphoreSlim 限流并行。保持 static：并行阶段不碰实例状态，锁只留给汇总判定。
        /// </summary>
        /// <param name="timeoutMs">单点读取超时(ms)，由调用方从 <see cref="HardwareWatchdogSettings"/> 带入</param>
        private static async Task<StationAlarmSnapshot?> ReadStationAlarmBitsAsync(
            string stationName,
            IReadOnlyList<HardwareAlarmPoint> points,
            IPlcClient plc,
            SemaphoreSlim semaphore,
            int timeoutMs,
            CancellationToken token)
        {
            await semaphore.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var readings = new List<(HardwareAlarmPoint Point, bool Raw)>(points.Count);
                foreach (HardwareAlarmPoint point in points)
                {
                    bool raw = await ReadBitSafeAsync(plc, point, timeoutMs, token).ConfigureAwait(false);
                    readings.Add((point, raw));
                }
                return new StationAlarmSnapshot(stationName, readings);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            finally
            {
                semaphore.Release();
            }
        }
        
        /// <summary>
        /// 单工位报警快照汇总判定：在轮询线程上顺序执行，确保边沿检测的上一轮状态正确。
        /// </summary>
        private void ProcessAlarmSnapshot(StationAlarmSnapshot snapshot)
        {
            foreach ((HardwareAlarmPoint point, bool raw) in snapshot.Readings)
            {
                // 诊断：每个报警位首次成功读到值时记录一次原始值（一次性，不刷屏）——
                // 若始终为 false 且现场已点亮报警，多为"模拟器只写保持寄存器/未建模线圈区"导致 ReadBool 恒 0。
                string diagKey = BuildKey(snapshot.StationName, point.Key);
                bool firstRead;
                lock (_stateLock)
                {
                    firstRead = _diagnosticLogged.Add(diagKey);
                }
                if (firstRead)
                {
                    AppLogger.Debug($"报警位首次读取 工位 {snapshot.StationName} 地址 {point.Address} 原始值={raw}", "Alarm", category: LogCategory.Device);
                }
        
                // 按监视点声明的触发方式把原始位折算成「报警是否成立」：低电平/下降沿型取反
                bool alarmed = point.Trigger is HwAlarmTrigger.LowLevel or HwAlarmTrigger.FallingEdge ? !raw : raw;
                // 电平型：成立期间每轮重报（有意的续期——表现层 AlarmCenter 按 Key 去重，
                // 只会重置既有卡片的计时而不新增），故故障保持期间卡片常驻；故障消失后按档自动收起
                bool levelTriggered = point.Trigger is HwAlarmTrigger.HighLevel or HwAlarmTrigger.LowLevel;
                string key = BuildKey(snapshot.StationName, point.Key);
        
                bool was;
                lock (_stateLock)
                {
                    _lastStates.TryGetValue(key, out was);
                    _lastStates[key] = alarmed;
                }
        
                // 未连接复位后的首轮：电平型立即重报，边沿型等下一次上升沿
                if (alarmed && (!was || levelTriggered))
                {
                    if (!was)
                    {
                        AppLogger.Warn($"工位 {snapshot.StationName} 硬件报警：{point.Message}", "Alarm", category: LogCategory.Device);
                    }
                    AlarmRaised?.Invoke(this, new HardwareAlarmEventArgs(snapshot.StationName, point));
                }
                else if (!alarmed && was)
                {
                    AppLogger.Info($"工位 {snapshot.StationName} 硬件报警解除：{point.Message}", "Alarm", category: LogCategory.Device);
                    AlarmCleared?.Invoke(this, new HardwareAlarmEventArgs(snapshot.StationName, point));
                }
            }
        }

        private void ResetStation(string stationName, IReadOnlyList<HardwareAlarmPoint> points)
        {
            lock (_stateLock)
            {
                foreach (HardwareAlarmPoint point in points)
                {
                    _lastStates[BuildKey(stationName, point.Key)] = false;
                }
            }
        }

        /// <summary>单个报警位读取（带超时；异常吞并记日志并返回 false：不因一次性读失败刷屏或中断整轮）。</summary>
        private static async Task<bool> ReadBitSafeAsync(IPlcClient plc, HardwareAlarmPoint point, int timeoutMs, CancellationToken token)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(timeoutMs);
            try
            {
                // 位/线圈报警直接读 Bool；字寄存器报警读 UInt16，非 0 视为高电平成立。
                return point.ReadKind == HwAlarmReadKind.Word
                    ? await plc.ReadAsync<ushort>(point.Address, timeoutCts.Token).ConfigureAwait(false) != 0
                    : await plc.ReadAsync<bool>(point.Address, timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                // 超时（非外部取消）：静默返回 false，下轮重试
                return false;
            }
            catch (PlcNotConnectedException)
            {
                // PLC 离线：客户端层已快速失败，设备层/重连服务已暴露状态，
                // 此处静默返回避免每轮巡检按点位刷日志
                return false;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"读取硬件报警位 {point.Address} 失败：{ex.Message}", "Alarm", category: LogCategory.Device);
                return false;
            }
        }

        private static string BuildKey(string stationName, string alarmKey) => $"{stationName}|{alarmKey}";

        /// <summary>停止轮询（随 DI 容器释放自动调用）。</summary>
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _cts?.Cancel();
            _cts?.Dispose();
        }
    }
}
