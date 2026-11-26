using System.Threading.Channels;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.FiniteStateMachine.Runtime
{
    /// <summary>
    /// 有限状态机实现。
    /// 事件循环以 <see cref="Task"/> 运行（<see cref="Channel{T}"/> 替代旧 BlockingCollection，
    /// <c>await foreach</c> 消费事件并 <c>await</c> 各状态操作，全链路真异步、无 sync-over-async）：
    /// 事件由 <see cref="TriggerEventAsync"/> 投递到通道，循环依次处理转换（OnExit → OnTransition → OnEnter → Execute）。
    /// 状态的驻留行为（ExecuteAsync）作为并行任务运行：驻留循环期间到达的转换事件会取消并等待旧驻留任务退出后立即处理；
    /// 按取消退出属正常路径，不计入错误。事件处理异常被捕获、经 <see cref="AppLogger"/> 留痕并触发 <see cref="Faulted"/>，
    /// 状态机进入 <see cref="MachineStatus.Error"/> 但事件循环继续。停机/释放对循环退出做 3s 有界等待（F1-④），
    /// 超时记 Error 日志并放弃等待（循环任务不会阻止进程退出）。
    /// </summary>
    internal sealed class StateMachine : IStateMachine
    {
        /// <summary>停机/释放时等待事件循环退出的上限（F1-④）</summary>
        private static readonly TimeSpan ShutdownJoinTimeout = TimeSpan.FromSeconds(3);

        private readonly Dictionary<string, IState> _states;
        private readonly List<ITransition> _transitions;
        private readonly StateMachineContext _context;
        private readonly object _lifecycleLock = new();

        // 事件通道：每次启动重建（通道不可在完成/取消后复用），停止时 Writer.TryComplete 收尾
        private Channel<StateEvent> _eventChannel = Channel.CreateUnbounded<StateEvent>();
        private CancellationTokenSource? _cancellationTokenSource;
        private Task? _loopTask;
        private volatile MachineStatus _status = MachineStatus.Stopped;
        private volatile string _currentState = string.Empty;
        private volatile string? _lastError;
        private bool _disposed;

        // 当前状态驻留任务及其取消源：仅事件循环读写
        private Task _running = Task.CompletedTask;
        private CancellationTokenSource? _stateCts;

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public string CurrentState => _currentState;

        /// <inheritdoc />
        public MachineStatus Status => _status;

        /// <inheritdoc />
        public string? LastError => _lastError;

        /// <inheritdoc />
        public IStateMachineContext Context => _context;

        /// <inheritdoc />
        public event EventHandler<string>? StateChanged;

        /// <inheritdoc />
        public event EventHandler<StateMachineFaultedEventArgs>? Faulted;

        /// <summary>
        /// 创建状态机。状态与转换由构建器校验后传入
        /// </summary>
        internal StateMachine(
            string name,
            IReadOnlyDictionary<string, IState> states,
            IReadOnlyList<ITransition> transitions)
        {
            Name = name;
            _states = new Dictionary<string, IState>(states, StringComparer.Ordinal);
            _transitions = [.. transitions];
            _context = new StateMachineContext(name);
        }

        /// <inheritdoc />
        public Task StartAsync(string initialState, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentException.ThrowIfNullOrWhiteSpace(initialState);

            lock (_lifecycleLock)
            {
                if (_status is MachineStatus.Running or MachineStatus.Starting or MachineStatus.Stopping)
                {
                    throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_FSMRunning"], Name));
                }
                if (!_states.ContainsKey(initialState))
                {
                    throw new KeyNotFoundException(string.Format(LanguageManager.Instance["EXC_FSMNoInitialState"], Name, initialState));
                }

                _status = MachineStatus.Starting;
                _lastError = null;
                // 每轮启动重建通道（上一轮已停机/退出，通道不可复用）
                _eventChannel = Channel.CreateUnbounded<StateEvent>();
                _cancellationTokenSource = new CancellationTokenSource();
                _context.CancellationToken = _cancellationTokenSource.Token;

                TaskCompletionSource startup = new(TaskCreationOptions.RunContinuationsAsynchronously);
                CancellationToken loopToken = _cancellationTokenSource.Token;
                // F1-②：事件循环改为 async Task 主循环（线程池承载），取代独立 Thread + BlockingCollection
                _loopTask = Task.Run(() => RunLoopAsync(initialState, startup, loopToken), CancellationToken.None);

                return startup.Task;
            }
        }

        /// <inheritdoc />
        public async Task StopAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            Task? loop;
            lock (_lifecycleLock)
            {
                loop = _loopTask;
                if (loop is null || loop.IsCompleted)
                {
                    _status = MachineStatus.Stopped;
                    return;
                }

                _status = MachineStatus.Stopping;
                // 投递停止信号，事件循环收到后跳出 await foreach 并在 finally 退出当前状态
                _eventChannel.Writer.TryWrite(StateEvent.CreateStop());
            }

            // F1-④：有界等待循环退出，超时不再无限挂起调用方（如 Station.cs 的同步等待路径）
            await WaitForLoopExitAsync(loop, cancellationToken).ConfigureAwait(false);
        }

        /// <inheritdoc />
        public Task TriggerEventAsync(string eventName, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentException.ThrowIfNullOrWhiteSpace(eventName);

            if (_status is not (MachineStatus.Running or MachineStatus.Error))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_FSMNotRunning"], Name, _status));
            }

            _eventChannel.Writer.TryWrite(StateEvent.CreateTrigger(eventName));
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public IReadOnlyList<string> GetAvailableEvents()
        {
            string state = _currentState;
            return _transitions
                .Where(t => string.Equals(t.FromState, state, StringComparison.Ordinal))
                .Select(t => t.TriggerEvent)
                .Distinct(StringComparer.Ordinal)
                .ToList();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;

            try
            {
                Task? loop = _loopTask;
                if (loop is not null && !loop.IsCompleted)
                {
                    _status = MachineStatus.Stopping;
                    _eventChannel.Writer.TryWrite(StateEvent.CreateStop());
                    // F1-④：Dispose 为同步接口，用有界 Wait 取代旧 _thread.Join()；超时记日志不抛
                    if (!loop.Wait(ShutdownJoinTimeout))
                    {
                        AppLogger.Error($"状态机 {Name} 释放时事件循环 {ShutdownJoinTimeout.TotalSeconds:0}s 内未退出，放弃等待（后台任务不阻止进程退出）", "StateMachine", category: LogCategory.System);
                    }
                }
            }
            catch (Exception ex)
            {
                // 停止失败时继续清理
                AppLogger.Error($"状态机 {Name} 释放异常：{ex.Message}", ex, "StateMachine", category: LogCategory.System);
            }

            _cancellationTokenSource?.Cancel();
            _cancellationTokenSource?.Dispose();
            _eventChannel.Writer.TryComplete();
        }

        /// <summary>
        /// 事件循环主任务：进入初始状态后依次处理通道事件。全链路 await，无 sync-over-async。
        /// </summary>
        private async Task RunLoopAsync(string initialState, TaskCompletionSource startup, CancellationToken loopToken)
        {
            try
            {
                // 进入初始状态（驻留行为并行运行，不阻塞事件循环）
                try
                {
                    await EnterStateAsync(initialState, loopToken).ConfigureAwait(false);
                    _status = MachineStatus.Running;
                    startup.TrySetResult();
                }
                catch (Exception ex)
                {
                    RaiseFault(ex, initialState);
                    startup.TrySetException(ex);
                    return;
                }

                try
                {
                    await foreach (StateEvent stateEvent in _eventChannel.Reader.ReadAllAsync(loopToken).ConfigureAwait(false))
                    {
                        if (stateEvent.IsStop)
                        {
                            break;
                        }
                        await ProcessEventAsync(stateEvent, loopToken).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    // 取消令牌触发时的正常退出路径
                }
            }
            finally
            {
                // 先终止驻留任务再退出当前状态：否则事件循环无法结束，StopAsync 的有界等待会超时
                await InterruptRunningStateAsync().ConfigureAwait(false);

                // 退出当前状态
                if (_currentState.Length > 0 && _states.TryGetValue(_currentState, out IState? current))
                {
                    try
                    {
                        await current.OnExitAsync(_context, CancellationToken.None).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        // 退出状态失败不阻止循环结束，仅留痕
                        AppLogger.Error($"状态机 {Name} 退出状态 '{_currentState}' 异常：{ex.Message}", ex, "StateMachine", category: LogCategory.System);
                    }
                }
                _currentState = string.Empty;
                _context.UpdateCurrentState(string.Empty);
                _status = MachineStatus.Stopped;
                _stateCts?.Dispose();
                _stateCts = null;
            }
        }

        /// <summary>
        /// 处理单个触发事件：查找转换 → 守卫 → 中断旧驻留 → OnExit → OnTransition → OnEnter。
        /// 单个事件异常经 <see cref="RaiseFault"/> 留痕并转 Error，事件循环继续。
        /// </summary>
        private async Task ProcessEventAsync(StateEvent stateEvent, CancellationToken loopToken)
        {
            ITransition? transition = FindTransition(_currentState, stateEvent.Name);
            if (transition is null)
            {
                // 无匹配转换，事件被忽略（不打断当前驻留）
                return;
            }

            string stateAtFault = _currentState;
            try
            {
                if (!transition.Guard(_context))
                {
                    // 守卫条件不满足，事件被忽略（不打断当前驻留）
                    return;
                }

                // 驻留循环可能正在运行（如校验/清零检查等待中）：转换前取消并等待其退出
                await InterruptRunningStateAsync().ConfigureAwait(false);

                if (_states.TryGetValue(transition.FromState, out IState? fromState))
                {
                    await fromState.OnExitAsync(_context, loopToken).ConfigureAwait(false);
                }

                await transition.OnTransitionAsync(_context, loopToken).ConfigureAwait(false);

                await EnterStateAsync(transition.ToState, loopToken).ConfigureAwait(false);
                _status = MachineStatus.Running;
            }
            catch (OperationCanceledException)
            {
                // 停机取消导致的退出属正常路径，不计错误
            }
            catch (Exception ex)
            {
                // 单个事件处理失败：留痕 + 进入 Error，事件循环继续
                RaiseFault(ex, stateAtFault);
            }
        }

        /// <summary>若当前状态驻留任务未完成：取消其关联令牌并等待退出（有界：驻留循环为轮询型）</summary>
        private async Task InterruptRunningStateAsync()
        {
            if (_running.IsCompleted)
            {
                return;
            }

            try { _stateCts?.Cancel(); }
            catch (ObjectDisposedException) { /* 已释放，视同已取消 */ }

            try { await _running.ConfigureAwait(false); }
            catch { /* 驻留任务自身异常已由 RunStateAsync 降级，双重保险 */ }
        }

        /// <summary>
        /// 进入目标状态：异步完成 OnEnter 与状态上报后，将驻留行为作为并行任务启动即返回
        /// （不阻塞事件循环等待 ExecuteAsync 完成，使驻留期间到达的事件能立即生效）
        /// </summary>
        private async Task EnterStateAsync(string stateName, CancellationToken cancellationToken)
        {
            IState state = _states.TryGetValue(stateName, out IState? target)
                ? target
                : throw new KeyNotFoundException(string.Format(LanguageManager.Instance["EXC_FSMStateNotFound"], Name, stateName));

            _currentState = stateName;
            _context.UpdateCurrentState(stateName);

            await state.OnEnterAsync(_context, cancellationToken).ConfigureAwait(false);

            // 初始化完成后立即上报进入状态：ExecuteAsync 为驻留循环，
            // 若等其完成再上报会导致 UI 状态显示滞后一个周期
            StateChanged?.Invoke(this, stateName);

            // 上一个状态的取消源已退出（InterruptRunningStateAsync/自然完成），释放后再建新的
            _stateCts?.Dispose();
            CancellationTokenSource stateCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            _stateCts = stateCts;
            _running = RunStateAsync(state, stateCts.Token);
        }

        /// <summary>驻留行为宿主任务：按取消退出为正常路径，其余异常留痕并转 Error 状态</summary>
        private async Task RunStateAsync(IState state, CancellationToken stateToken)
        {
            try
            {
                await state.ExecuteAsync(_context, stateToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // 转换/停机会取消驻留任务：正常退出，不是错误
            }
            catch (Exception ex)
            {
                RaiseFault(ex, _currentState);
            }
        }

        /// <summary>
        /// 统一失败留痕：置 Error 状态、写 LastError、经 AppLogger 记录、触发 Faulted 事件（订阅者异常吞掉并记录）。
        /// </summary>
        private void RaiseFault(Exception ex, string? state)
        {
            _status = MachineStatus.Error;
            _lastError = ex.ToString();
            AppLogger.Error($"状态机 {Name} 在状态 '{state}' 处理异常：{ex.Message}", ex, "StateMachine", category: LogCategory.System);

            try
            {
                Faulted?.Invoke(this, new StateMachineFaultedEventArgs { Exception = ex, State = state });
            }
            catch (Exception sub)
            {
                // 订阅者异常不得影响事件循环继续
                AppLogger.Error($"状态机 {Name} Faulted 订阅者异常：{sub.Message}", sub, "StateMachine", category: LogCategory.System);
            }
        }

        /// <summary>
        /// F1-④：有界等待事件循环退出。超时记 Error 并放弃等待（循环任务不会阻止进程退出）。
        /// </summary>
        private async Task WaitForLoopExitAsync(Task loop, CancellationToken cancellationToken)
        {
            Task winner = await Task.WhenAny(loop, Task.Delay(ShutdownJoinTimeout, cancellationToken)).ConfigureAwait(false);
            if (winner != loop)
            {
                AppLogger.Error($"状态机 {Name} 停机时事件循环 {ShutdownJoinTimeout.TotalSeconds:0}s 内未退出，放弃等待（后台任务不阻止进程退出）", "StateMachine", category: LogCategory.System);
                return;
            }
            try { await loop.ConfigureAwait(false); }
            catch { /* 循环自身退出异常已在留痕处记录 */ }
        }

        /// <summary>
        /// 查找从指定状态出发、由指定事件触发的第一个转换
        /// </summary>
        private ITransition? FindTransition(string fromState, string eventName)
        {
            return _transitions.FirstOrDefault(t =>
                string.Equals(t.FromState, fromState, StringComparison.Ordinal)
                && string.Equals(t.TriggerEvent, eventName, StringComparison.Ordinal));
        }

        /// <summary>
        /// 内部事件：触发事件或停止信号
        /// </summary>
        private readonly struct StateEvent
        {
            public StateEvent(string name, bool isStop)
            {
                Name = name;
                IsStop = isStop;
            }

            /// <summary>
            /// 事件名称
            /// </summary>
            public string Name { get; }

            /// <summary>
            /// 是否为停止信号
            /// </summary>
            public bool IsStop { get; }

            public static StateEvent CreateTrigger(string eventName) => new(eventName, false);

            public static StateEvent CreateStop() => new(string.Empty, true);
        }
    }
}
