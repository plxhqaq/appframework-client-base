using AppFramework.Hardware.ControlCard.Abstractions;

namespace AppFramework.Hardware.ControlCard.Models
{
    /// <summary>
    /// 运动轴实时状态快照
    /// </summary>
    public sealed class AxisState
    {
        /// <summary>
        /// 轴序号，从 0 开始
        /// </summary>
        public int AxisIndex { get; init; }

        /// <summary>
        /// 当前位置（用户坐标系）
        /// </summary>
        public double CurrentPosition { get; init; }

        /// <summary>
        /// 当前速度
        /// </summary>
        public double CurrentSpeed { get; init; }

        /// <summary>
        /// 轴状态
        /// </summary>
        public AxisStatus Status { get; init; }

        /// <summary>
        /// 是否处于报警状态
        /// </summary>
        public bool IsAlarmed { get; init; }
    }
}
