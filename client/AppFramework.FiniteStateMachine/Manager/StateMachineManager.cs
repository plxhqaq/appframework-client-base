using System.Collections.Concurrent;
using AppFramework.Core.Internationalization;
using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.FiniteStateMachine.Manager
{
    /// <summary>
    /// 状态机管理器实现。
    /// 统一管理所有已注册状态机的生命周期，支持按名称查找。线程安全。
    /// </summary>
    public sealed class StateMachineManager : IStateMachineManager, IDisposable
    {
        private readonly ConcurrentDictionary<string, IStateMachine> _machines = new(StringComparer.OrdinalIgnoreCase);
        private bool _disposed;

        /// <inheritdoc />
        public void Register(IStateMachine stateMachine)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ArgumentNullException.ThrowIfNull(stateMachine);

            if (!_machines.TryAdd(stateMachine.Name, stateMachine))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_DuplicateFSM"], stateMachine.Name));
            }
        }

        /// <inheritdoc />
        public IStateMachine Get(string name)
        {
            return GetOrDefault(name)
                ?? throw new KeyNotFoundException(string.Format(LanguageManager.Instance["EXC_FSMNotFound"], name));
        }

        /// <inheritdoc />
        public IStateMachine? GetOrDefault(string name)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _machines.TryGetValue(name, out IStateMachine? machine) ? machine : null;
        }

        /// <inheritdoc />
        public IReadOnlyDictionary<string, IStateMachine> GetAll()
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // F1-③：返回快照副本，避免向调用方暴露实时可变的内部字典（枚举期间并发注册/注销导致的不一致）
            return new Dictionary<string, IStateMachine>(_machines, StringComparer.OrdinalIgnoreCase);
        }

        /// <inheritdoc />
        public async Task StartAllAsync(string initialState, CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            foreach (IStateMachine machine in _machines.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (machine.Status == MachineStatus.Stopped)
                {
                    try
                    {
                        await machine.StartAsync(initialState, cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 启动失败时继续处理下一个，不中断整体流程
                    }
                }
            }
        }

        /// <inheritdoc />
        public async Task StopAllAsync(CancellationToken cancellationToken = default)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            foreach (IStateMachine machine in _machines.Values)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (machine.Status is MachineStatus.Running or MachineStatus.Starting
                    or MachineStatus.Paused or MachineStatus.Error)
                {
                    try
                    {
                        await machine.StopAsync(cancellationToken).ConfigureAwait(false);
                    }
                    catch
                    {
                        // 停止失败时继续处理下一个，不中断整体流程
                    }
                }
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

            foreach (IStateMachine machine in _machines.Values)
            {
                try
                {
                    machine.Dispose();
                }
                catch
                {
                    // 释放失败时继续处理下一个
                }
            }
            _machines.Clear();
        }
    }
}
