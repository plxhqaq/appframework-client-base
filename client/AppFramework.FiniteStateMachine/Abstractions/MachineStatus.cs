namespace AppFramework.FiniteStateMachine.Abstractions
{
    /// <summary>
    /// 状态机运行状态
    /// </summary>
    public enum MachineStatus
    {
        /// <summary>
        /// 已停止或未启动
        /// </summary>
        Stopped = 0,

        /// <summary>
        /// 启动中（正在进入初始状态）
        /// </summary>
        Starting = 1,

        /// <summary>
        /// 运行中，事件循环已就绪
        /// </summary>
        Running = 2,

        /// <summary>
        /// 已暂停，事件仍入队但不处理
        /// </summary>
        Paused = 3,

        /// <summary>
        /// 停止中（正在退出当前状态）
        /// </summary>
        Stopping = 4,

        /// <summary>
        /// 错误。事件处理抛出异常后进入，可继续触发事件恢复
        /// </summary>
        Error = 5
    }
}
