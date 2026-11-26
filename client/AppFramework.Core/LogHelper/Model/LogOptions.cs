using System.Text;

namespace AppFramework.Core.LogHelper.Model
{
    /// <summary>
    /// 日志配置选项
    /// </summary>
    public class LogOptions
    {
        /// <summary>
        /// 默认输出模板。字段顺序固定为「时间 | 线程 | 来源 | 分类 | 级别 | 内容」，
        /// 是《历史日志查询》解析器的格式契约：改这里必须同步
        /// <see cref="Query.LogFileParser"/> 与对应单测，否则历史日志页会读不出新行。
        /// <para>
        /// 级别用 <c>{Level:u3}</c> 输出 INF/WRN/ERR 三字码。旧模板写成 <c>{Level:u3,-5}</c>，
        /// Serilog 不支持「格式+对齐」并用，会回退成枚举全称（Information/Warning），
        /// 既占地方又失去了列对齐。
        /// </para>
        /// </summary>
        public const string DefaultOutputTemplate =
            "{Timestamp:yyyy-MM-dd HH:mm:ss,fff} [T:{ThreadId}] [{SourceContext}] [{Category}] {Level:u3} - {Message:lj}{NewLine}{Exception}";

        /// <summary>
        /// 日志文件根目录。为空时使用 {应用根}\Data\Logs
        /// </summary>
        public string? Directory { get; set; }

        /// <summary>
        /// 日志文件名前缀，滚动时间会追加在其后。默认 "Log"，
        /// 即按天滚动时生成 Log\Log20250907.txt
        /// </summary>
        public string FileNamePrefix { get; set; } = "Log";

        /// <summary>
        /// 是否创建日期目录名
        /// </summary>
        public bool IsCreateDateDirectoryName { get; set; } = true;

        /// <summary>
        /// 写入文件的最低级别，低于该级别的日志不落盘（仍会进入内存供界面查看）。默认 Debug
        /// </summary>
        public LogLevel MinimumLevel { get; set; } = LogLevel.Debug;

        /// <summary>
        /// 文件滚动周期。默认按天
        /// </summary>
        public LogRollingInterval RollingInterval { get; set; } = LogRollingInterval.Day;

        /// <summary>
        /// 单个日志文件大小上限（字节），超出后在同一时间周期内追加序号滚动。默认 1GB
        /// </summary>
        public long FileSizeLimitBytes { get; set; } = 1024 * 1024 * 1024;

        /// <summary>
        /// 保留的日志文件数量上限，超出后删除最旧文件。默认 null 表示不限制
        /// </summary>
        public int? RetainedFileCountLimit { get; set; } = null;

        /// <summary>
        /// 是否同时输出到控制台，便于开发调试。默认 false
        /// </summary>
        public bool WriteToConsole { get; set; }

        /// <summary>
        /// 日志输出模板（Serilog 模板语法）。默认与旧 log4net 格式一致
        /// </summary>
        public string OutputTemplate { get; set; } = DefaultOutputTemplate;

        /// <summary>
        /// 日志文件编码。默认不带 BOM 的 UTF-8
        /// </summary>
        public Encoding Encoding { get; set; } = new UTF8Encoding(false);

        /// <summary>
        /// 内存中保留的日志条目上限，供界面查看。小于等于 0 表示不限制。默认 5000
        /// </summary>
        public int MaxLogEntries { get; set; } = 5000;

        /// <summary>
        /// 解析实际生效的日志目录
        /// </summary>
        public string ResolveDirectory()
        {
            return string.IsNullOrWhiteSpace(Directory)
                ? Utils.AppPathPlaceholder.DefaultLogsDirectory
                : Path.GetFullPath(Directory);
        }

        /// <summary>
        /// 解析实际生效的日志文件路径（不含滚动后缀）
        /// </summary>
        public string ResolveFilePath()
        {
            string prefix = string.IsNullOrWhiteSpace(FileNamePrefix) ? "Log" : FileNamePrefix;
            if (IsCreateDateDirectoryName)
                return Path.Combine(ResolveDirectory(), DateTime.Now.ToString("yyyy"), DateTime.Now.ToString("MM"), $"{prefix}.txt");
            else
                return Path.Combine(ResolveDirectory(), $"{prefix}.txt");

        }
    }
}
