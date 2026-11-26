using AppFramework.Core.Internationalization;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.FiniteStateMachine.Runtime;

namespace AppFramework.FiniteStateMachine.Configuration
{
    /// <summary>
    /// 状态机构建器。
    /// 以流式方式装配状态与转换，校验后构建 <see cref="IStateMachine"/> 实例。
    /// </summary>
    public sealed class StateMachineBuilder
    {
        private readonly string _name;
        private readonly Dictionary<string, IState> _states = new(StringComparer.Ordinal);
        private readonly List<ITransition> _transitions = [];

        private StateMachineBuilder(string name)
        {
            _name = name;
        }

        /// <summary>
        /// 创建指定名称的构建器
        /// </summary>
        /// <param name="name">状态机名称（通常与所属工位同名）</param>
        public static StateMachineBuilder Create(string name)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);
            return new StateMachineBuilder(name);
        }

        /// <summary>
        /// 添加状态。名称重复时抛出异常
        /// </summary>
        /// <param name="state">状态实现</param>
        public StateMachineBuilder AddState(IState state)
        {
            ArgumentNullException.ThrowIfNull(state);

            if (!_states.TryAdd(state.Name, state))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_DuplicateState"], _name, state.Name));
            }
            return this;
        }

        /// <summary>
        /// 添加转换实例
        /// </summary>
        /// <param name="transition">转换实现</param>
        public StateMachineBuilder AddTransition(ITransition transition)
        {
            ArgumentNullException.ThrowIfNull(transition);
            ValidateTransition(transition);
            _transitions.Add(transition);
            return this;
        }

        /// <summary>
        /// 以委托方式添加转换
        /// </summary>
        /// <param name="name">转换名称</param>
        /// <param name="fromState">源状态名称</param>
        /// <param name="toState">目标状态名称</param>
        /// <param name="triggerEvent">触发事件名称</param>
        /// <param name="guard">守卫条件委托，为空时始终通过</param>
        /// <param name="action">转换动作委托，可为空</param>
        public StateMachineBuilder AddTransition(
            string name,
            string fromState,
            string toState,
            string triggerEvent,
            Func<IStateMachineContext, bool>? guard = null,
            Func<IStateMachineContext, CancellationToken, Task>? action = null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(name);

            DelegatesTransition transition = new(name, fromState, toState, triggerEvent, guard, action);
            ValidateTransition(transition);
            _transitions.Add(transition);
            return this;
        }

        /// <summary>
        /// 构建状态机。至少需要一个状态
        /// </summary>
        public IStateMachine Build()
        {
            if (_states.Count == 0)
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_FSMNeedState"], _name));
            }
            return new StateMachine(_name, _states, _transitions);
        }

        /// <summary>
        /// 校验转换引用的状态是否已定义
        /// </summary>
        private void ValidateTransition(ITransition transition)
        {
            if (!_states.ContainsKey(transition.FromState))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_TransitionRefSrcMissing"], _name, transition.Name, transition.FromState));
            }
            if (!_states.ContainsKey(transition.ToState))
            {
                throw new InvalidOperationException(string.Format(LanguageManager.Instance["EXC_TransitionRefDstMissing"], _name, transition.Name, transition.ToState));
            }
        }
    }

    /// <summary>
    /// 委托式转换实现
    /// </summary>
    internal sealed class DelegatesTransition : ITransition
    {
        private readonly Func<IStateMachineContext, bool>? _guard;
        private readonly Func<IStateMachineContext, CancellationToken, Task>? _action;

        public DelegatesTransition(
            string name,
            string fromState,
            string toState,
            string triggerEvent,
            Func<IStateMachineContext, bool>? guard,
            Func<IStateMachineContext, CancellationToken, Task>? action)
        {
            Name = name;
            FromState = fromState;
            ToState = toState;
            TriggerEvent = triggerEvent;
            _guard = guard;
            _action = action;
        }

        /// <inheritdoc />
        public string Name { get; }

        /// <inheritdoc />
        public string FromState { get; }

        /// <inheritdoc />
        public string ToState { get; }

        /// <inheritdoc />
        public string TriggerEvent { get; }

        /// <inheritdoc />
        public bool Guard(IStateMachineContext context)
        {
            return _guard is null || _guard(context);
        }

        /// <inheritdoc />
        public Task OnTransitionAsync(IStateMachineContext context, CancellationToken cancellationToken = default)
        {
            return _action?.Invoke(context, cancellationToken) ?? Task.CompletedTask;
        }
    }
}
