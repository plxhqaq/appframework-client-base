namespace AppFramework.Core.LogHelper.Model
{
    /// <summary>
    /// 分类的文本形态：文件里写英文 token（稳定、可解析），界面显示走本地化键 <c>LOG_CAT_{token}</c>。
    /// token 与枚举一一对应，<see cref="Query.LogFileParser"/> 依赖该集合判定旧格式行（无分类段）。
    /// </summary>
    public static class LogCategoryText
    {
        /// <summary>
        /// 本地化键前缀
        /// </summary>
        public const string ResourceKeyPrefix = "LOG_CAT_";

        private static readonly IReadOnlyDictionary<LogCategory, string> Tokens = new Dictionary<LogCategory, string>
        {
            [LogCategory.System] = nameof(LogCategory.System),
            [LogCategory.UserAction] = nameof(LogCategory.UserAction),
            [LogCategory.Config] = nameof(LogCategory.Config),
            [LogCategory.External] = nameof(LogCategory.External),
            [LogCategory.Device] = nameof(LogCategory.Device),
            [LogCategory.Test] = nameof(LogCategory.Test),
            [LogCategory.Data] = nameof(LogCategory.Data),
            [LogCategory.Security] = nameof(LogCategory.Security)
        };

        /// <summary>
        /// 取分类的英文 token（写日志文件用）
        /// </summary>
        public static string ToToken(LogCategory category)
        {
            return Tokens.TryGetValue(category, out string? token) ? token : nameof(LogCategory.System);
        }

        /// <summary>
        /// 按 token 反解分类；未知 token 回退 <see cref="LogCategory.System"/>
        /// </summary>
        public static LogCategory Parse(string? token)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                return LogCategory.System;
            }

            foreach (KeyValuePair<LogCategory, string> pair in Tokens)
            {
                if (string.Equals(pair.Value, token, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Key;
                }
            }

            return LogCategory.System;
        }

        /// <summary>
        /// 判断给定文本是否为合法分类 token（历史日志解析时用它区分「分类段」与「来源段」）
        /// </summary>
        public static bool IsToken(string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            foreach (string token in Tokens.Values)
            {
                if (string.Equals(token, text, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// 全部分类（界面筛选按此顺序铺开）
        /// </summary>
        public static IReadOnlyList<LogCategory> All { get; } =
        [
            LogCategory.System,
            LogCategory.UserAction,
            LogCategory.Config,
            LogCategory.External,
            LogCategory.Device,
            LogCategory.Test,
            LogCategory.Data,
            LogCategory.Security
        ];
    }
}
