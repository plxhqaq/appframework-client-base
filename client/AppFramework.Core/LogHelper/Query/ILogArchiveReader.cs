namespace AppFramework.Core.LogHelper.Query
{
    /// <summary>
    /// 历史日志读取：扫描 <c>{日志根}\{yyyy}\{MM}</c> 下的日志文件并按条件过滤。
    /// 与界面无关，供历史日志窗口与命令行/测试共用。
    /// </summary>
    public interface ILogArchiveReader
    {
        /// <summary>
        /// 日志根目录（绝对路径），供界面「打开日志目录」复用同一来源
        /// </summary>
        string LogRootDirectory { get; }

        /// <summary>
        /// 按条件查询历史日志。全程响应取消，命中上限即停并在结果里置 <see cref="LogQueryResult.Truncated"/>。
        /// </summary>
        Task<LogQueryResult> QueryAsync(LogQueryFilter filter, CancellationToken cancellationToken = default);
    }
}
