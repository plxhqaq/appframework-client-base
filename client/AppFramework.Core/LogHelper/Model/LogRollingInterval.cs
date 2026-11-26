namespace AppFramework.Core.LogHelper.Model
{
    /// <summary>
    /// 日志文件滚动周期
    /// </summary>
    public enum LogRollingInterval
    {
        /// <summary>
        /// 不按时间滚动，仅按文件大小滚动
        /// </summary>
        Infinite = 0,

        /// <summary>
        /// 按年滚动
        /// </summary>
        Year = 1,

        /// <summary>
        /// 按月滚动
        /// </summary>
        Month = 2,

        /// <summary>
        /// 按天滚动
        /// </summary>
        Day = 3,

        /// <summary>
        /// 按小时滚动
        /// </summary>
        Hour = 4,

        /// <summary>
        /// 按分钟滚动
        /// </summary>
        Minute = 5
    }
}
