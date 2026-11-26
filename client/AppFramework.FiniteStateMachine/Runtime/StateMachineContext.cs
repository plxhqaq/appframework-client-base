using System.Collections.Concurrent;
using AppFramework.FiniteStateMachine.Abstractions;

namespace AppFramework.FiniteStateMachine.Runtime
{
    /// <summary>
    /// 状态机上下文实现。
    /// 参数字典线程安全，跨状态共享数据
    /// </summary>
    internal sealed class StateMachineContext : IStateMachineContext
    {
        private readonly ConcurrentDictionary<string, object> _parameters = new(StringComparer.Ordinal);

        /// <inheritdoc />
        public string StationName { get; }

        /// <inheritdoc />
        public string CurrentState { get; private set; } = string.Empty;

        /// <inheritdoc />
        public IDictionary<string, object> Parameters => _parameters;

        /// <inheritdoc />
        public CancellationToken CancellationToken { get; internal set; }

        /// <summary>
        /// 创建上下文
        /// </summary>
        /// <param name="stationName">所属工位（状态机）名称</param>
        internal StateMachineContext(string stationName)
        {
            StationName = stationName;
        }

        /// <summary>
        /// 更新当前状态名称。由状态机线程在状态切换后调用
        /// </summary>
        internal void UpdateCurrentState(string stateName)
        {
            CurrentState = stateName;
        }

        /// <inheritdoc />
        public T? GetParameter<T>(string key)
        {
            return _parameters.TryGetValue(key, out object? value) && value is T typed ? typed : default;
        }

        /// <inheritdoc />
        public void SetParameter(string key, object value)
        {
            _parameters[key] = value;
        }
    }
}
