namespace AppFramework.Hardware.ControlCard.Abstractions
{
    /// <summary>
    /// 运动轴状态
    /// </summary>
    public enum AxisStatus
    {
        /// <summary>
        /// 空闲，静止且无报警
        /// </summary>
        Idle = 0,

        /// <summary>
        /// 运动中
        /// </summary>
        Moving = 1,

        /// <summary>
        /// 回零中
        /// </summary>
        Homing = 2,

        /// <summary>
        /// 报警
        /// </summary>
        Error = 3,

        /// <summary>
        /// 轴禁用（伺服关闭）
        /// </summary>
        Disabled = 4
    }

    /// <summary>
    /// 运动模式
    /// </summary>
    public enum MotionMode
    {
        /// <summary>
        /// 绝对定位：目标位置为坐标系绝对坐标
        /// </summary>
        Absolute = 0,

        /// <summary>
        /// 相对定位：目标位置为相对当前位置的偏移量
        /// </summary>
        Relative = 1
    }
}
