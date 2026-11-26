namespace AppFramework.FiniteStateMachine.Abstractions
{
    /// <summary>
    /// 状态机事件处理异常时 <see cref="IStateMachine.Faulted"/> 事件的参数。
    /// 状态机进入 <see cref="MachineStatus.Error"/> 后事件循环继续，本参数携带失败现场供上层告警/留痕。
    /// </summary>
    public sealed class StateMachineFaultedEventArgs : EventArgs
    {
        /// <summary>
        /// 导致失败的原始异常（未被状态机吞掉，保留完整现场）
        /// </summary>
        public required Exception Exception { get; init; }

        /// <summary>
        /// 失败发生时所处状态名称（可能为空字符串表示启动初始状态即失败）
        /// </summary>
        public required string? State { get; init; }

        /// <summary>
        /// 失败发生的 UTC 时刻
        /// </summary>
        public DateTime UtcTimestamp { get; init; } = DateTime.UtcNow;
    }
}
