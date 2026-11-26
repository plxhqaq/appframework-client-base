using AppFramework.Core.LogHelper.Model;

namespace AppFramework.Core.LogHelper.Query
{
    /// <summary>
    /// 历史日志查询条件。时间区间为闭区间，级别与分类集合为空表示不限。
    /// </summary>
    public sealed class LogQueryFilter
    {
        /// <summary>默认单次查询返回上限，防止一次拉满整个历史目录卡住界面</summary>
        public const int DefaultMaxEntries = 20000;

        /// <summary>
        /// 起始时间（含）
        /// </summary>
        public DateTime Start { get; set; } = DateTime.Today;

        /// <summary>
        /// 结束时间（含）
        /// </summary>
        public DateTime End { get; set; } = DateTime.Now;

        /// <summary>
        /// 级别过滤，为空或空集合表示不限级别
        /// </summary>
        public IReadOnlyCollection<LogLevel>? Levels { get; set; }

        /// <summary>
        /// 分类过滤，为空或空集合表示不限分类
        /// </summary>
        public IReadOnlyCollection<LogCategory>? Categories { get; set; }

        /// <summary>
        /// 关键词（不区分大小写，匹配内容 / 来源 / 异常文本），为空表示不限
        /// </summary>
        public string? Keyword { get; set; }

        /// <summary>
        /// 返回条目上限，小于等于 0 时取 <see cref="DefaultMaxEntries"/>
        /// </summary>
        public int MaxEntries { get; set; } = DefaultMaxEntries;

        /// <summary>
        /// 实际生效的条目上限
        /// </summary>
        public int EffectiveMaxEntries => MaxEntries > 0 ? MaxEntries : DefaultMaxEntries;

        /// <summary>
        /// 关键词是否为空（空则跳过关键词匹配，省去逐条拼接）
        /// </summary>
        public bool HasKeyword => !string.IsNullOrWhiteSpace(Keyword);

        /// <summary>
        /// 判断单条日志是否命中全部条件
        /// </summary>
        public bool Matches(LogEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);

            if (entry.Time < Start || entry.Time > End)
            {
                return false;
            }

            if (Levels is { Count: > 0 } && !Levels.Contains(entry.Level))
            {
                return false;
            }

            if (Categories is { Count: > 0 } && !Categories.Contains(entry.Category))
            {
                return false;
            }

            return !HasKeyword || MatchesKeyword(entry);
        }

        private bool MatchesKeyword(LogEntry entry)
        {
            string keyword = Keyword!.Trim();
            return Contains(entry.Message, keyword)
                || Contains(entry.Source, keyword)
                || Contains(entry.ExceptionText, keyword);
        }

        private static bool Contains(string? text, string keyword)
        {
            return !string.IsNullOrEmpty(text) && text.Contains(keyword, StringComparison.OrdinalIgnoreCase);
        }
    }
}
