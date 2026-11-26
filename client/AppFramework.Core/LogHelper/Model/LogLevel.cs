namespace AppFramework.Core.LogHelper.Model
{
    /// <summary>
    /// 日志级别。使用自有枚举，避免接口暴露 Serilog / log4net 等具体日志框架的类型。
    /// </summary>
    public enum LogLevel
    {
        /// <summary>
        /// 详细跟踪信息
        /// </summary>
        Verbose = 0,

        /// <summary>
        /// 调试信息
        /// </summary>
        Debug = 1,

        /// <summary>
        /// 常规信息
        /// </summary>
        Information = 2,

        /// <summary>
        /// 警告
        /// </summary>
        Warning = 3,

        /// <summary>
        /// 错误
        /// </summary>
        Error = 4,

        /// <summary>
        /// 致命错误，通常导致程序退出
        /// </summary>
        Fatal = 5
    }
}
