using AppFramework.Entity.History.Base;

namespace AppFramework.Data.Service.History
{
    /// <summary>
    /// 重测限制窗口统计：某码在某模块、指定时间窗内的测试次数与最新一条结果。
    /// </summary>
    /// <param name="TotalCount">窗口内测试总次数</param>
    /// <param name="OkCount">窗口内合格次数</param>
    /// <param name="NgCount">窗口内不合格次数</param>
    /// <param name="HasLatestRecord">窗口内是否存在记录</param>
    /// <param name="LatestResult">窗口内最新一条的结果（无记录时为 <see cref="ResultType.None"/>）</param>
    public sealed record RetestWindowSnapshot(
        int TotalCount,
        int OkCount,
        int NgCount,
        bool HasLatestRecord,
        ResultType LatestResult);
}
