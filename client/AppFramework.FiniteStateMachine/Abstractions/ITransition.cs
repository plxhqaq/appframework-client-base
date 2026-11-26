namespace AppFramework.FiniteStateMachine.Abstractions
{
    /// <summary>
    /// 状态机转换接口。
    /// 描述从源状态到目标状态的切换规则：触发事件 + 守卫条件 + 转换动作。
    /// </summary>
    public interface ITransition
    {
        /// <summary>
        /// 转换名称，在所属状态机内唯一
        /// </summary>
        string Name { get; }

        /// <summary>
        /// 源状态名称
        /// </summary>
        string FromState { get; }

        /// <summary>
        /// 目标状态名称
        /// </summary>
        string ToState { get; }

        /// <summary>
        /// 触发事件名称
        /// </summary>
        string TriggerEvent { get; }

        /// <summary>
        /// 守卫条件。返回 false 时本次触发被忽略，状态保持不变
        /// </summary>
        /// <param name="context">状态机上下文</param>
        bool Guard(IStateMachineContext context);

        /// <summary>
        /// 转换动作。在源状态 OnExit 之后、目标状态 OnEnter 之前执行
        /// </summary>
        /// <param name="context">状态机上下文</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task OnTransitionAsync(IStateMachineContext context, CancellationToken cancellationToken = default);
    }
}
