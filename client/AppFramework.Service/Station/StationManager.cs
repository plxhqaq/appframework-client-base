using System.Collections.Concurrent;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.ControlCard.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Service.Station.Models;

namespace AppFramework.Service.Station
{
    /// <summary>
    /// 工位管理器实现。
    /// 按配置从各子系统管理器解析组件并装配工位，统一管理工位生命周期。线程安全。
    /// C4（G5-3）：降为实现细节（internal），不再出现在 Core 公共 API；对外只由 <see cref="IStationManager"/> 抽象。
    /// </summary>
    internal sealed class StationManager : IStationManager, IDisposable
    {
        /// <summary>工位启动按工位并行的并发上限（C6：正常路径收益小，降级/离线路径避免串行超时累加）</summary>
        private const int StartParallelism = 4;

        private readonly IStateMachineManager _stateMachineManager;
        private readonly IMotionControlCardManager _motionControlCardManager;
        private readonly IPlcManager _plcManager;
        private readonly ConcurrentDictionary<string, Station> _stations = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        /// <summary>
        /// 创建工位管理器
        /// </summary>
        /// <param name="stateMachineManager">状态机管理器</param>
        /// <param name="motionControlCardManager">运动控制卡管理器</param>
        /// <param name="plcManager">PLC 管理器</param>
        public StationManager(
            IStateMachineManager stateMachineManager,
            IMotionControlCardManager motionControlCardManager,
            IPlcManager plcManager)
        {
            _stateMachineManager = stateMachineManager;
            _motionControlCardManager = motionControlCardManager;
            _plcManager = plcManager;
        }

        /// <inheritdoc />
        public Station CreateStation(StationConfig config)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(config);
            ArgumentException.ThrowIfNullOrWhiteSpace(config.StationName);
            ArgumentException.ThrowIfNullOrWhiteSpace(config.StateMachineName);

            if (_stations.ContainsKey(config.StationName))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_DuplicateStation"], config.StationName));
            }

            // 解析状态机
            IStateMachine stateMachine = _stateMachineManager.Get(config.StateMachineName);

            // 解析运动控制卡（可选）；配置了名称但找不到时降级为"无运动控制"而非抛异常（D10）
            IMotionControlCard? motionControlCard = null;
            if (!string.IsNullOrWhiteSpace(config.MotionControlCardName))
            {
                motionControlCard = _motionControlCardManager.GetOrDefault(config.MotionControlCardName);
                if (motionControlCard is null)
                {
                    AppLogger.Error(
                        $"工位「{config.StationName}」配置的运动控制卡「{config.MotionControlCardName}」未注册，工位降级为无运动控制。",
                        "Station", category: LogCategory.Device);
                }
            }

            // 解析 PLC 客户端集合
            Dictionary<string, IPlcClient> plcClients = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in config.PlcClientNames)
            {
                plcClients[pair.Key] = _plcManager.Get(pair.Value);
            }

            Station station = new(
                config.StationName,
                stateMachine,
                motionControlCard,
                plcClients,
                config.InitialState);

            if (!_stations.TryAdd(config.StationName, station))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_DuplicateStation"], config.StationName));
            }
            return station;
        }

        /// <inheritdoc />
        public Station GetStation(string name)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _stations.TryGetValue(name, out Station? station)
                ? station
                : throw new KeyNotFoundException(string.Format(LanguageManager.Instance["EXC_StationNotFound"], name));
        }

        /// <inheritdoc />
        public void UpdateStationPlcClients(string name, IReadOnlyDictionary<string, string> plcClientNames)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(plcClientNames);

            Station station = GetStation(name);
            Dictionary<string, IPlcClient> plcClients = new(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> pair in plcClientNames)
            {
                plcClients[pair.Key] = _plcManager.Get(pair.Value);
            }
            station.UpdatePlcClients(plcClients);
        }

        /// <inheritdoc />
        public IReadOnlyList<Station> GetAllStations()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return [.. _stations.Values];
        }

        /// <inheritdoc />
        public async Task StartStationAsync(string name, CancellationToken cancellationToken = default)
        {
            Station station = GetStation(name);
            await station.StartAsync([], cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task<bool> EnsureStationRunningAsync(string name, CancellationToken cancellationToken = default)
        {
            Station station = GetStation(name);
            return await station.EnsureStateMachineRunningAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public async Task StopStationAsync(string name, CancellationToken cancellationToken = default)
        {
            Station station = GetStation(name);
            await station.StopAsync(cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 启动全部工位（C6：按工位并行，<c>SemaphoreSlim(StartParallelism)</c> 限流）。硬件连接失败已在
        /// <see cref="Station.StartAsync"/> 内降级（状态机仍离线启动），故这里只会因状态机启动真失败而抛；
        /// 失败工位停在 Error，后续由设备重连路径（<see cref="EnsureStationRunningAsync"/>）补启动。
        /// 并行安全依据：各 <see cref="Station"/> 持独立状态机与独立 PLC 客户端集合，启动前均为 Stopped，无竞态。
        /// </summary>
        /// <inheritdoc />
        public async Task StartAllAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            using var semaphore = new SemaphoreSlim(StartParallelism);
            List<Task> tasks = [];
            foreach (Station station in _stations.Values)
            {
                tasks.Add(StartStationAsync(station, semaphore, cancellationToken));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks).ConfigureAwait(false);
            }
        }

        /// <summary>单工位启动（由并发循环调用）：限流获取令牌后启动，单工位失败吞并继续其他，取消时安静退出。</summary>
        private static async Task StartStationAsync(Station station, SemaphoreSlim semaphore, CancellationToken token)
        {
            try
            {
                await semaphore.WaitAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            try
            {
                if (station.Status is StationStatus.Ready or StationStatus.Stopped)
                {
                    try
                    {
                        await station.StartAsync([], token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch
                    {
                        // 启动失败时继续处理其他工位，不中断整体流程
                    }
                }
            }
            finally
            {
                semaphore.Release();
            }
        }

        /// <inheritdoc />
        public async Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            foreach (Station station in _stations.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (station.Status is StationStatus.Running or StationStatus.Error)
                {
                    try
                    {
                        await station.StopAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 停止失败时继续处理下一个，不中断整体流程
                    }
                }
            }
        }

        /// <inheritdoc />
        public void RemoveStation(string name)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_stations.TryRemove(name, out Station? station))
            {
                station.Dispose();
            }
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            foreach (Station station in _stations.Values)
            {
                try
                {
                    station.Dispose();
                }
                catch
                {
                    // 释放失败时继续处理下一个
                }
            }
            _stations.Clear();
        }
    }
}
