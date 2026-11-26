// ============================================================================
//  文件：HardwareReconnectService.cs
//  说明：硬件统一重连 + 心跳后台服务（DI 单例）。
//        - 统一心跳：对全部已连接且 ProbeMode != None 的设备按固定周期探测存活
//          （与 AutoReconnect 开关无关，职责是让连接状态真实）；连续多次探测失败
//          判定失联后 DisconnectAsync 收敛状态并释放半开的 socket 资源，
//          设备主页状态即时变灰。
//        - 自动重连：仅对勾选 AutoReconnect 的未连接设备生效，按配置的间隔秒
//          重试；间隔为 0 时走指数退避（1s 起步倍增，封顶 60s），成功后重置。
//        心跳判失联的设备自然落入重连路径，构成"检测 → 断开收敛 → 重连"闭环。
//        周期/阈值/超时统一收到 HardwareWatchdog.json（阶段 4 D3），不逐设备配置；本服务在构造时读一次。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.Manager;

namespace AppFramework.Orchestration.Hardware
{
    /// <summary>
    /// 硬件统一重连与心跳服务实现。主循环仍为 1s tick 单线程调度，
    /// 但心跳探测与重连尝试已改为并行执行（C1 阶段 3，SemaphoreSlim 限流），
    /// 字典状态由 <see cref="_dictLock"/> 保护，设备移除经 <see cref="IHardwareRegistry.DeviceRemoved"/> 清理。
    /// </summary>
    public sealed class HardwareReconnectService : IDisposable
    {
        /// <summary>节奏参数（tick 间隔/心跳周期与阈值/探测超时/退避边界），来自 <see cref="HardwareWatchdogSettings"/></summary>
        private readonly HardwareWatchdogSettings _watchdog;

        private readonly IHardwareRegistry _registry;
        private readonly object _dictLock = new();
        private readonly Dictionary<string, DateTime> _nextAttempt = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _heartbeatFailures = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _backoffSeconds = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>测试钩子：返回当前心跳失败计数的快照（仅用于单元测试断言）。</summary>
        internal Dictionary<string, int> HeartbeatFailureSnapshot
        {
            get { lock (_dictLock) { return new Dictionary<string, int>(_heartbeatFailures); } }
        }
        private CancellationTokenSource? _cts;
        private bool _disposed;

        /// <param name="registry">统一硬件注册表（设备清单数据源）</param>
        /// <param name="configManager">配置管理器（读硬件看门狗调参）；传 <c>null</c> = 无容器/单元测试场景，取默认值</param>
        public HardwareReconnectService(IHardwareRegistry registry, IConfigManager? configManager = null)
        {
            _registry = registry ?? throw new ArgumentNullException(nameof(registry));
            // 阶段 4 D3：节奏参数只在构造时读一次——避免每 tick 一次深拷贝，也避免运行中途改值让在飞探测与字典状态错位
            _watchdog = configManager?.Get<HardwareWatchdogSettings>() ?? new HardwareWatchdogSettings();
        }

        /// <summary>启动后台循环（幂等；应用启动连接自启动设备后调用）</summary>
        public void Start()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_cts is not null)
            {
                return;
            }

            _registry.DeviceRemoved += OnDeviceRemoved;
            _cts = new CancellationTokenSource();
            _ = Task.Run(() => RunLoopAsync(_cts.Token), CancellationToken.None);
            AppLogger.Info("硬件统一重连/心跳服务已启动", "Hardware", category: LogCategory.Device);
        }

        private async Task RunLoopAsync(CancellationToken token)
        {
            int tick = 0;
            while (!token.IsCancellationRequested)
            {
                try
                {
                    await Task.Delay(_watchdog.TickIntervalMs, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                tick++;
                try
                {
                    if (tick % _watchdog.HeartbeatEveryTicks == 0)
                    {
                        await RunHeartbeatPassAsync(token).ConfigureAwait(false);
                    }
                    await RunReconnectPassAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"硬件重连/心跳循环异常：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
                }
            }
        }

        /// <summary>
        /// 心跳巡检（C1 并行化）：按设备并发探测存活，SemaphoreSlim 限流防止同时发起过多连接探测。
        /// 各设备独立，字典状态已由 <see cref="_dictLock"/> 保护，并发安全。
        /// </summary>
        internal async Task RunHeartbeatPassAsync(CancellationToken token)
        {
            using var semaphore = new SemaphoreSlim(_watchdog.HardwareParallelism);
            List<Task> tasks = [];

            foreach (IHardwareDevice device in _registry.Devices)
            {
                if (token.IsCancellationRequested
                    || device.State != HardwareConnectionState.Connected
                    || device.ProbeMode == HeartbeatProbeMode.None)
                {
                    continue;
                }

                tasks.Add(ProbeDeviceHeartbeatAsync(device, semaphore, token));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
        }

        /// <summary>单设备心跳探测（由并发循环调用；字典写操作在 _dictLock 内，设备操作各自独立）</summary>
        private async Task ProbeDeviceHeartbeatAsync(IHardwareDevice device, SemaphoreSlim semaphore, CancellationToken token)
        {
            await semaphore.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (token.IsCancellationRequested)
                {
                    return;
                }

                string key = BuildKey(device);
                bool alive = await ProbeWithTimeoutAsync(device, _watchdog.ProbeTimeoutMs, token).ConfigureAwait(false);
                if (alive)
                {
                    lock (_dictLock)
                    {
                        _heartbeatFailures.Remove(key);
                    }
                    return;
                }

                int failures;
                lock (_dictLock)
                {
                    failures = (_heartbeatFailures.TryGetValue(key, out int count) ? count : 0) + 1;
                    _heartbeatFailures[key] = failures;
                }
                if (failures < _watchdog.HeartbeatFailThreshold)
                {
                    AppLogger.Warn($"硬件 {device.Name} 心跳探测失败 {failures}/{_watchdog.HeartbeatFailThreshold} 次", "Hardware", category: LogCategory.Device);
                    return;
                }

                // 判定失联：断开收敛状态并释放半开资源（DisconnectAsync 幂等）；
                // 勾选了自动重连的设备随后由重连路径接手
                lock (_dictLock)
                {
                    _heartbeatFailures.Remove(key);
                }
                AppLogger.Warn($"硬件 {device.Name} 心跳连续 {_watchdog.HeartbeatFailThreshold} 次失败，判定失联，已断开连接", "Hardware", category: LogCategory.Device);
                try
                {
                    await device.DisconnectAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"硬件 {device.Name} 失联断开异常：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
                }
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>单次心跳探测（带超时；异常与超时均计为失败）。保持 static：并行探测不碰实例状态。</summary>
        /// <param name="timeoutMs">探测超时(ms)，由调用方从 <see cref="HardwareWatchdogSettings"/> 带入</param>
        private static async Task<bool> ProbeWithTimeoutAsync(IHardwareDevice device, int timeoutMs, CancellationToken token)
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(timeoutMs);
            try
            {
                return await device.ProbeAliveAsync(timeoutCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"硬件 {device.Name} 心跳探测异常：{ex.Message}", "Hardware", category: LogCategory.Device);
                return false;
            }
        }

        /// <summary>
        /// 重连巡检（C1 并行化）：按设备并发尝试连接，SemaphoreSlim 限流。
        /// 各设备 ConnectAsync 独立（各自内部 _stateLock 保护），退避字典由 _dictLock 保护。
        /// </summary>
        internal async Task RunReconnectPassAsync()
        {
            using var semaphore = new SemaphoreSlim(_watchdog.HardwareParallelism);
            List<Task> tasks = [];

            foreach (IHardwareDevice device in _registry.Devices)
            {
                string key = BuildKey(device);
                if (device.State == HardwareConnectionState.Connected)
                {
                    // 已连接（手动/自动）即清理退避状态
                    lock (_dictLock)
                    {
                        _nextAttempt.Remove(key);
                        _backoffSeconds.Remove(key);
                    }
                    continue;
                }
                if (!device.AutoReconnect || device.State == HardwareConnectionState.Connecting)
                {
                    continue;
                }

                DateTime now = DateTime.UtcNow;
                bool due;
                lock (_dictLock)
                {
                    due = !_nextAttempt.TryGetValue(key, out DateTime next) || now >= next;
                }
                if (!due)
                {
                    continue;
                }

                tasks.Add(TryReconnectDeviceAsync(device, key, semaphore));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
        }

        /// <summary>单设备重连尝试（由并发循环调用）</summary>
        private async Task TryReconnectDeviceAsync(IHardwareDevice device, string key, SemaphoreSlim semaphore)
        {
            await semaphore.WaitAsync().ConfigureAwait(false);
            try
            {
                bool connected = false;
                try
                {
                    connected = await device.ConnectAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"硬件 {device.Name} 自动重连异常：{ex.Message}", ex, "Hardware", category: LogCategory.Device);
                }

                if (connected)
                {
                    lock (_dictLock)
                    {
                        _nextAttempt.Remove(key);
                        _backoffSeconds.Remove(key);
                    }
                    AppLogger.Info($"硬件 {device.Name} 自动重连成功", "Hardware", category: LogCategory.Device);
                    return;
                }

                int delaySeconds;
                lock (_dictLock)
                {
                    if (device.ReconnectIntervalSeconds > 0)
                    {
                        delaySeconds = device.ReconnectIntervalSeconds;
                    }
                    else
                    {
                        // 指数退避：1s 起步倍增，封顶 60s（阶段 4 D2：倍增公式收口到 RetryPolicy，判据与数值不变；
                        // 阶段 4 D3：起始/封顶秒改从 HardwareWatchdog.json 读）
                        int prevSeconds = _backoffSeconds.TryGetValue(key, out int prev) ? prev : 0;
                        delaySeconds = RetryPolicy.NextBackoffSeconds(prevSeconds, _watchdog.BackoffBaseSeconds, _watchdog.BackoffMaxSeconds);
                        _backoffSeconds[key] = delaySeconds;
                    }
                    _nextAttempt[key] = DateTime.UtcNow.AddSeconds(delaySeconds);
                }
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <summary>设备被热重载移除：清理该设备的重连/心跳状态</summary>
        private void OnDeviceRemoved(object? sender, IHardwareDevice device)
        {
            string key = BuildKey(device);
            lock (_dictLock)
            {
                _nextAttempt.Remove(key);
                _heartbeatFailures.Remove(key);
                _backoffSeconds.Remove(key);
            }
        }

        private static string BuildKey(IHardwareDevice device) => $"{device.Category}:{device.Name}";

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            _registry.DeviceRemoved -= OnDeviceRemoved;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }
}
