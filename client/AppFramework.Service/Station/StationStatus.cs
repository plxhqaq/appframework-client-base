namespace AppFramework.Service.Station
{
    /// <summary>
    /// 工位状态
    /// </summary>
    public enum StationStatus
    {
        /// <summary>
        /// 已创建，尚未启动
        /// </summary>
        Ready = 0,

        /// <summary>
        /// 启动中（正在连接硬件并进入初始状态）
        /// </summary>
        Starting = 1,

        /// <summary>
        /// 运行中（状态机事件循环已就绪）
        /// </summary>
        Running = 2,

        /// <summary>
        /// 停止中（正在退出状态并断开硬件）
        /// </summary>
        Stopping = 3,

        /// <summary>
        /// 已停止
        /// </summary>
        Stopped = 4,

        /// <summary>
        /// 错误（启动或停止过程失败）
        /// </summary>
        Error = 5
    }
}
