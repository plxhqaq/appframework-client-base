namespace AppFramework.Service.Station.Models
{
    /// <summary>
    /// 工位配置。
    /// 描述一个工位装配了哪些硬件与状态机，
    /// 可 JSON 序列化以便档案系统持久化与导入导出
    /// </summary>
    public sealed class StationConfig
    {
        /// <summary>
        /// 工位名称，全局唯一
        /// </summary>
        public string StationName { get; set; } = string.Empty;

        /// <summary>
        /// 状态机名称。对应 <see cref="FiniteStateMachine.Abstractions.IStateMachine.Name"/>，
        /// 启动工位时从 <see cref="FiniteStateMachine.Abstractions.IStateMachineManager"/> 按名称解析
        /// </summary>
        public string StateMachineName { get; set; } = string.Empty;

        /// <summary>
        /// 状态机启动后的初始状态名称
        /// </summary>
        public string InitialState { get; set; } = "Idle";

        /// <summary>
        /// 工位绑定的运动控制卡名称。为空表示该工位无运动控制
        /// </summary>
        public string? MotionControlCardName { get; set; }

        /// <summary>
        /// 工位绑定的 PLC 客户端集合。键为逻辑用途（如 "Main"、"Safety"），值为 PLC 名称
        /// </summary>
        public Dictionary<string, string> PlcClientNames { get; set; } = [];

        /// <summary>
        /// 工位级参数。启动前写入状态机上下文供各状态读取
        /// </summary>
        public Dictionary<string, object> Parameters { get; set; } = [];
    }
}
