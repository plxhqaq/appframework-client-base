using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Model;
using ReactiveUI;

namespace AppFramework.ViewModels.Logging
{
    /// <summary>
    /// 历史日志列表的一行。只做展示：解析与过滤都在 Core 侧完成，这里不持有可变状态。
    /// <para>
    /// <see cref="LevelText"/> / <see cref="CategoryText"/> 是本地化计算属性，语言切换时由
    /// <see cref="HistoryLogViewModel"/> 统一抬 PropertyChanged 刷新，避免逐行订阅造成 N 份事件。
    /// </para>
    /// </summary>
    public sealed class LogEntryRow : ReactiveObject
    {
        public LogEntryRow(LogEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            Time = entry.Time;
            Level = entry.Level;
            Category = entry.Category;
            Source = entry.Source;
            Message = entry.Message;
            ExceptionText = entry.ExceptionText;
        }

        /// <summary>日志时间</summary>
        public DateTime Time { get; }

        /// <summary>日志级别（行底色与徽标配色按它切换）</summary>
        public LogLevel Level { get; }

        /// <summary>日志分类</summary>
        public LogCategory Category { get; }

        /// <summary>来源模块 / 类名</summary>
        public string Source { get; }

        /// <summary>日志内容</summary>
        public string Message { get; }

        /// <summary>异常堆栈（无异常时为空串）</summary>
        public string ExceptionText { get; }

        /// <summary>时间列文本（同日查询时省掉日期）</summary>
        public string TimeText => Time.ToString("HH:mm:ss.fff");

        /// <summary>时间列悬停提示（含日期，跨天结果可区分）</summary>
        public string TimeToolTip => Time.ToString("yyyy-MM-dd HH:mm:ss.fff");

        /// <summary>级别徽标文本（本地化）</summary>
        public string LevelText => LanguageManager.Instance[$"LOG_Level_{Level}"];

        /// <summary>分类徽标文本（本地化）</summary>
        public string CategoryText => LanguageManager.Instance[LogCategoryText.ResourceKeyPrefix + LogCategoryText.ToToken(Category)];

        /// <summary>是否携带异常堆栈（决定详情区是否显示堆栈块）</summary>
        public bool HasException => !string.IsNullOrEmpty(ExceptionText);

        /// <summary>语言切换后刷新两处本地化文本</summary>
        public void RefreshLocalization()
        {
            this.RaisePropertyChanged(nameof(LevelText));
            this.RaisePropertyChanged(nameof(CategoryText));
        }
    }
}
