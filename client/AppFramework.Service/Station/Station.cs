using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.ControlCard.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;

namespace AppFramework.Service.Station
{
    /// <summary>
    /// 工位实体。
    /// 聚合一个工位运行所需的全部组件：状态机、运动控制卡与 PLC 客户端。
    /// 实例由 <see cref="StationManager"/> 创建，生命周期为「连接硬件 → 启动状态机」与反向关闭
    /// </summary>
    public sealed class Station : IDisposable
    {
        private volatile StationStatus _status = StationStatus.Ready;
        private volatile IReadOnlyDictionary<string, IPlcClient> _plcClients;
        private bool _disposed;

        /// <summary>
        /// 工位名称，全局唯一
        /// </summary>
        public string Name { get; }

        /// <summary>
        /// 工位绑定的状态机
        /// </summary>
        public IStateMachine StateMachine { get; }

        /// <summary>
        /// 工位绑定的运动控制卡。该工位未配置运动控制时为 null
        /// </summary>
        public IMotionControlCard? MotionControlCard { get; }

        /// <summary>
        /// 工位绑定的 PLC 客户端集合。键为逻辑用途（如 "Main"、"Safety"）。
        /// PLC 配置热重载时经 <see cref="UpdatePlcClients"/> 整体替换
        /// </summary>
        public IReadOnlyDictionary<string, IPlcClient> PlcClients => _plcClients;

        /// <summary>
        /// 工位初始状态名称（来自配置）
        /// </summary>
        public string InitialState { get; }

        /// <summary>
        /// 工位生命周期状态
        /// </summary>
        public StationStatus Status => _status;

        /// <summary>
        /// 状态机当前状态名称。未启动时为空字符串
        /// </summary>
        public string CurrentState => StateMachine.CurrentState;

        /// <summary>
        /// 状态机上下文，供外部读取或预置参数
        /// </summary>
        public IStateMachineContext Context => StateMachine.Context;

        /// <summary>
        /// 创建工位。由 <see cref="StationManager"/> 调用
        /// </summary>
        internal Station(
            string name,
            IStateMachine stateMachine,
            IMotionControlCard? motionControlCard,
            IReadOnlyDictionary<string, IPlcClient> plcClients,
            string initialState)
        {
            Name = name;
            StateMachine = stateMachine;
            MotionControlCard = motionControlCard;
            _plcClients = plcClients;
            InitialState = initialState;
        }

        /// <summary>
        /// 更新工位绑定的 PLC 客户端集合（PLC 配置热重载时调用；不重建工位与状态机）
        /// </summary>
        internal void UpdatePlcClients(IReadOnlyDictionary<string, IPlcClient> plcClients)
        {
            _plcClients = plcClients ?? throw new ArgumentNullException(nameof(plcClients));
        }

        /// <summary>
        /// 启动工位：写入配置参数 → 连接硬件 → 启动状态机。硬件连接失败只降级记日志（状态机仍离线启动，
        /// 重连后由编排层补入握手），仅状态机启动失败时置 Error 并抛出异常
        /// </summary>
        /// <param name="parameters">工位级参数，写入状态机上下文</param>
        /// <param name="cancellationToken">取消令牌</param>
        internal async Task StartAsync(Dictionary<string, object> parameters, CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_status is StationStatus.Running or StationStatus.Starting)
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_StationRunning"], Name));
            }

            _status = StationStatus.Starting;
            try
            {
                // 写入工位级参数到状态机上下文
                foreach (KeyValuePair<string, object> pair in parameters)
                {
                    StateMachine.Context.SetParameter(pair.Key, pair.Value);
                }

                // 连接运动控制卡（仅自启动设备；AutoStart=false 的在设备主页手动连接；失败降级）
                if (MotionControlCard is not null && MotionControlCard.AutoStart &&
                    MotionControlCard.State != HardwareConnectionState.Connected)
                {
                    await TryConnectHardwareAsync(MotionControlCard.Name, MotionControlCard.ConnectAsync, cancellationToken).ConfigureAwait(false);
                }

                // 连接 PLC 客户端（仅自启动设备；AutoStart=false 的在设备主页手动连接；失败降级）
                foreach (IPlcClient plcClient in PlcClients.Values)
                {
                    if (!plcClient.AutoStart || plcClient.IsConnected)
                    {
                        continue;
                    }
                    await TryConnectHardwareAsync(plcClient.Name, plcClient.ConnectAsync, cancellationToken).ConfigureAwait(false);
                }

                // 启动状态机
                await StateMachine.StartAsync(InitialState, cancellationToken).ConfigureAwait(false);

                _status = StationStatus.Running;
            }
            catch
            {
                _status = StationStatus.Error;
                throw;
            }
        }

        /// <summary>
        /// 启动阶段连接单个硬件：失败（返回 false 或抛异常）仅记警告日志并返回 false，
        /// 由调用方继续启动状态机（离线待机），硬件重连后由编排层补入握手
        /// </summary>
        private async Task<bool> TryConnectHardwareAsync(
            string hardwareName,
            Func<CancellationToken, Task<bool>> connectAsync,
            CancellationToken cancellationToken)
        {
            try
            {
                if (await connectAsync(cancellationToken).ConfigureAwait(false))
                {
                    return true;
                }
                AppLogger.Warn($"工位 {Name} 启动时硬件 {hardwareName} 连接失败，状态机仍以离线模式启动（硬件重连后自动恢复握手）", "Station", category: LogCategory.Device);
                return false;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"工位 {Name} 启动时硬件 {hardwareName} 连接异常：{ex.Message}，状态机仍以离线模式启动（硬件重连后自动恢复握手）", "Station", category: LogCategory.Device);
                return false;
            }
        }

        /// <summary>
        /// 硬件恢复后补启动状态机（幂等）：只起机器、不动硬件连接。
        /// 用于「启动时硬件未连上 → 之后重连」与「历史遗留守在 Error 的工位」两类自愈场景。
        /// 并发约定：仅由编排层每工位单飞路径调用（StationOrchestrator._handshakeInFlight），故不自建信号量
        /// （<see cref="_status"/> 已是 volatile）。
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        /// <returns>true = 本次真正启动了状态机；false = 无需补启动或补启动失败</returns>
        internal async Task<bool> EnsureStateMachineRunningAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            // 仅在「从未启动/已停止」时补启动：Running/Starting/Stopping 重入会抛 EXC_FSMRunning；
            // Error 表示测试过程中出错，重启机器会丢本轮上下文，交由既有人工路径处理
            if (_status is StationStatus.Starting or StationStatus.Stopping ||
                StateMachine.Status != MachineStatus.Stopped)
            {
                return false;
            }

            try
            {
                await StateMachine.StartAsync(InitialState, cancellationToken).ConfigureAwait(false);
                _status = StationStatus.Running;
                return true;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _status = StationStatus.Error;
                AppLogger.Error($"工位 {Name} 状态机补启动失败：{ex.Message}", ex, "Station", category: LogCategory.Device);
                return false;
            }
        }

        /// <summary>
        /// 停止工位：停止状态机 → 断开硬件。
        /// 停止状态机失败时仍尝试断开硬件
        /// </summary>
        /// <param name="cancellationToken">取消令牌</param>
        internal async Task StopAsync(CancellationToken cancellationToken)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_status is not (StationStatus.Running or StationStatus.Error))
            {
                return;
            }

            _status = StationStatus.Stopping;
            try
            {
                await StateMachine.StopAsync(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                // 断开硬件，单个失败继续处理下一个
                if (MotionControlCard is not null && MotionControlCard.State == HardwareConnectionState.Connected)
                {
                    try
                    {
                        await MotionControlCard.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 断开失败不阻止后续清理
                    }
                }
                foreach (IPlcClient plcClient in PlcClients.Values)
                {
                    if (plcClient.IsConnected)
                    {
                        try
                        {
                            await plcClient.DisconnectAsync(cancellationToken).ConfigureAwait(false);
                        }
                        catch
                        {
                            // 断开失败不阻止后续清理
                        }
                    }
                }
                _status = StationStatus.Stopped;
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

            // 工位不拥有硬件与状态机的生命周期（由各管理器统一管理），此处仅停止运行
            if (_status is StationStatus.Running or StationStatus.Error)
            {
                try
                {
                    StopAsync(CancellationToken.None).GetAwaiter().GetResult();
                }
                catch
                {
                    // 停止失败时继续
                }
            }
        }
    }
}
