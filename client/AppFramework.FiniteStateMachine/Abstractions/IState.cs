namespace AppFramework.FiniteStateMachine.Abstractions
{
    /// <summary>
    /// 状态机状态接口。
    /// 每个状态定义进入、退出与驻留行为，
    /// 具体状态机实现放在 AppFramework.FiniteStateMachine.状态机名称 项目中。
    /// </summary>
    public interface IState
    {
        /// <summary>
        /// 状态名称，在所属状态机内唯一
        /// </summary>
        string Name { get; }

        /// <summary>
        /// 进入状态时执行（转换目标切换后、驻留行为前）
        /// </summary>
        /// <param name="context">状态机上下文</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task OnEnterAsync(IStateMachineContext context, CancellationToken cancellationToken = default);

        /// <summary>
        /// 退出状态时执行（离开当前状态前）
        /// </summary>
        /// <param name="context">状态机上下文</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task OnExitAsync(IStateMachineContext context, CancellationToken cancellationToken = default);

        /// <summary>
        /// 状态驻留行为。进入状态后执行一次，
        /// 典型用途为触发运动指令、下发 PLC 信号或发起数据采集
        /// </summary>
        /// <param name="context">状态机上下文</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task ExecuteAsync(IStateMachineContext context, CancellationToken cancellationToken = default);
    }
}
