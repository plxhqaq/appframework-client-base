namespace AppFramework.Core.LogHelper.Model
{
    /// <summary>
    /// 内存中的一条日志记录，供界面查看与导出使用
    /// </summary>
    public class LogEntry
    {
        /// <summary>
        /// 记录时间
        /// </summary>
        public DateTime Time { get; set; }

        /// <summary>
        /// 日志级别
        /// </summary>
        public LogLevel Level { get; set; }

        /// <summary>
        /// 日志分类（与级别正交，供界面按维度筛选）。默认 <see cref="LogCategory.System"/>，
        /// 旧格式日志文件解析出来同样落此默认值。
        /// </summary>
        public LogCategory Category { get; set; } = LogCategory.System;

        /// <summary>
        /// 日志内容
        /// </summary>
        public string Message { get; set; } = string.Empty;

        /// <summary>
        /// 日志来源（模块 / 类名）
        /// </summary>
        public string Source { get; set; } = string.Empty;

        /// <summary>
        /// 关联异常，可为空。历史日志查询从文件解析时无法还原异常对象，该属性恒为空，
        /// 堆栈文本见 <see cref="ExceptionText"/>。
        /// </summary>
        public Exception? Exception { get; set; }

        /// <summary>
        /// 异常堆栈文本：内存日志取 <see cref="Exception"/> 的完整文本，
        /// 历史日志查询取文件里逐行的续行原文。两条路径统一在这里暴露给界面与导出。
        /// </summary>
        public string ExceptionText { get; set; } = string.Empty;

        /// <summary>
        /// 产生日志的托管线程 Id
        /// </summary>
        public int ThreadId { get; set; }

        /// <summary>
        /// 级别的文本形式，便于界面直接绑定
        /// </summary>
        public string LevelText => Level.ToString();

        /// <summary>
        /// 分类的英文 token，便于界面直接绑定（本地化显示由界面层转换）
        /// </summary>
        public string CategoryToken => LogCategoryText.ToToken(Category);

        /// <summary>
        /// 是否携带异常（界面据此显示「有堆栈」标记）
        /// </summary>
        public bool HasException => Exception is not null || !string.IsNullOrEmpty(ExceptionText);
    }
}
