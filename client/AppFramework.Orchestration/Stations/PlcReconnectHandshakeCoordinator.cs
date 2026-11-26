using System.Collections.Concurrent;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Hardware.Abstractions;
using AppFramework.Module;
using AppFramework.Service.Station;

namespace AppFramework.Orchestration.Stations
{
    /// <summary>
    /// 工位 PLC 重连握手协调器（G5-4 拆分自 <see cref="StationOrchestrator"/> 的「PLC 重连握手」职责）。
    /// 承载各工位 PLC 设备的连接状态订阅生命周期（换实例先退订旧再订阅新，修复订阅挂旧实例失联）、
    /// 每工位单飞去抖、以及「连接后补启动状态机 + 重入启动握手」的恢复重入。
    /// 逻辑与拆分前逐字一致（行为中性）：订阅句柄表与 in-flight 标志随本类内聚，编排服务仅通过
    /// <see cref="Hookup"/> / <see cref="HandshakeAsync"/> / <see cref="RecoverAsync"/> / <see cref="DetachAll"/> 驱动。
    /// </summary>
    internal sealed class PlcReconnectHandshakeCoordinator
    {
        private readonly IStationManager _stationManager;

        /// <summary>
        /// 各工位 PLC 设备的「重连重入握手」订阅句柄（设备实例 + 已注册委托，退订时需同引用）。
        /// 热重载换实例时先退订旧设备再订阅新设备，修复订阅挂旧实例导致的失联。
        /// </summary>
        private readonly Dictionary<string, PlcHandshakeSubscription> _subs = new(StringComparer.Ordinal);

        /// <summary>每工位握手 in-flight 标志（连接抖动/心跳重连风暴时单飞，忽略并发重入）</summary>
        private readonly ConcurrentDictionary<string, byte> _inFlight = new(StringComparer.Ordinal);

        public PlcReconnectHandshakeCoordinator(IStationManager stationManager)
            => _stationManager = stationManager ?? throw new ArgumentNullException(nameof(stationManager));

        /// <summary>
        /// 单工位启动握手：调用运行时生命周期钩子（幂等：重复写自动模式/采集标志安全）。
        /// 具体握手语义（自动模式待机 + 有档案下发运行参数、PLC 未连接降级）由各模块运行时实现；失败记录日志并继续。
        /// </summary>
        public async Task HandshakeAsync(IStationRuntime runtime, CancellationToken cancellationToken)
        {
            try
            {
                await runtime.OnStationStartedAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {runtime.StationName} 启动握手失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }
        }

        /// <summary>
        /// （重）订阅某工位 PLC 设备的连接状态：进入 Connected 时先补启动状态机、再重入启动握手。
        /// 先退订旧设备句柄再订阅当前 <see cref="IStationRuntime.PlcClient"/> 实例，
        /// 确保热重载换实例后恢复路径挂在最新设备上（无 PLC 工位则仅退订不订阅）。
        /// 补启动一并覆盖遗留停在 Error（状态机从未起过）的工位，使其无需重启应用即自愈。
        /// </summary>
        public void Hookup(string stationName, IStationRuntime runtime)
        {
            // 退订旧设备句柄（若有）：热重载换实例后旧订阅会失联并泄漏，须先解除
            if (_subs.TryGetValue(stationName, out PlcHandshakeSubscription? old))
            {
                old.Device.StateChanged -= old.Handler;
                _subs.Remove(stationName);
            }

            if (runtime.PlcClient is not IHardwareDevice device)
            {
                return;
            }

            EventHandler<HardwareStateChangedEventArgs> handler = (_, e) =>
            {
                if (e.NewState == HardwareConnectionState.Connected)
                {
                    _ = RecoverAsync(stationName, runtime);
                }
            };
            device.StateChanged += handler;
            _subs[stationName] = new PlcHandshakeSubscription(device, handler);
        }

        /// <summary>
        /// 重连触发的恢复重入：先补启动状态机（启动时硬件未连上的工位从未进入待机，
        /// 不补启动则 <see cref="IStationRuntime.PollIdleAsync"/> 的 Wait 前置永不满足），再重入启动握手。
        /// 每工位单飞去抖，避免连接抖动/心跳重连风暴并发重入；热重载后客户端已连接时的主动补握手亦走此路。
        /// </summary>
        public async Task RecoverAsync(string stationName, IStationRuntime runtime)
        {
            if (!_inFlight.TryAdd(stationName, 0))
            {
                return;
            }

            try
            {
                // 顺序要求：先起机器再握手 —— 机器先在 Wait，握手写的自动模式/采集标志才会被待机轮询消费
                if (await _stationManager.EnsureStationRunningAsync(stationName, CancellationToken.None).ConfigureAwait(false))
                {
                    AppLogger.Info($"工位 {stationName} 状态机已补启动（进入待机）", "Station", category: LogCategory.Device);
                }

                AppLogger.Info($"工位 {stationName} PLC 重新连接，重入启动握手（自动模式/采集标志初始化）", "Station", category: LogCategory.Device);
                await runtime.OnStationStartedAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"工位 {stationName} 重连恢复失败（补启动状态机/握手）：{ex.Message}", ex, "Station", category: LogCategory.Device);
            }
            finally
            {
                _inFlight.TryRemove(stationName, out _);
            }
        }

        /// <summary>退订全部工位 PLC 设备握手订阅（停止时防事件泄漏）。</summary>
        public void DetachAll()
        {
            foreach (PlcHandshakeSubscription sub in _subs.Values)
            {
                sub.Device.StateChanged -= sub.Handler;
            }
            _subs.Clear();
        }

        /// <summary>工位 PLC 设备握手订阅句柄（设备实例 + 已注册委托；退订需同引用）。</summary>
        private sealed record PlcHandshakeSubscription(
            IHardwareDevice Device,
            EventHandler<HardwareStateChangedEventArgs> Handler);
    }
}
