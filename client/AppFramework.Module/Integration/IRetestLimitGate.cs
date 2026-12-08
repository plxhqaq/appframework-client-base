// ============================================================================
//  文件：IRetestLimitGate.cs
//  说明：重测限制闸口契约与纯判定逻辑。闸口在扫码校验的「本地码规则通过之后、
//        在线校验之前」执行；判定所需的窗口统计由实现方从历史记录查询，
//        判定规则本身（RetestLimitPolicy）无 IO，便于单测。
// ============================================================================

using AppFramework.Core.Config.Model.Base;

namespace AppFramework.Module.Integration;

/// <summary>重测限制闸口判定结果。</summary>
/// <param name="IsAllowed">是否允许启动本次测试</param>
/// <param name="Message">拒绝原因（可直接写入 ErrorMessage）</param>
public sealed record RetestLimitDecision(bool IsAllowed, string? Message)
{
    /// <summary>放行。</summary>
    public static RetestLimitDecision Allow() => new(true, null);

    /// <summary>拒绝。</summary>
    public static RetestLimitDecision Deny(string message) => new(false, message);
}

/// <summary>
/// 时间窗内该码的测试统计（只含已完成的历史记录，不含本次尚未开始的测试）。
/// </summary>
/// <param name="TotalCount">窗口内测试总次数</param>
/// <param name="QualifiedCount">窗口内合格次数</param>
/// <param name="UnqualifiedCount">窗口内不合格次数</param>
/// <param name="HasLatestRecord">窗口内是否存在记录</param>
/// <param name="LatestIsQualified">窗口内最新一条是否为合格</param>
public readonly record struct RetestLimitWindow(
    int TotalCount,
    int QualifiedCount,
    int UnqualifiedCount,
    bool HasLatestRecord,
    bool LatestIsQualified);

/// <summary>重测限制闸口：按软件设置与历史记录判定是否允许启动测试。</summary>
public interface IRetestLimitGate
{
    /// <summary>
    /// 判定该码在当前模块下是否已达重测限制。
    /// </summary>
    /// <param name="barcode">清洗后的条码</param>
    /// <param name="moduleId">测试模块标识（统计范围限定为当前模块）</param>
    /// <param name="cancellationToken">取消令牌</param>
    /// <returns>放行或拒绝（拒绝带原因文案）</returns>
    Task<RetestLimitDecision> EvaluateAsync(
        string barcode,
        string moduleId,
        CancellationToken cancellationToken = default);
}

/// <summary>重测限制判定规则（纯函数）：次数判定含等号，即「已达限制次数」即拒绝。</summary>
public static class RetestLimitPolicy
{
    /// <summary>窗口统计是否已达限制。</summary>
    public static bool IsExceeded(RetestLimitMode mode, int limitCount, RetestLimitWindow window)
    {
        int limit = Math.Max(1, limitCount);
        return mode switch
        {
            RetestLimitMode.All => window.TotalCount >= limit,
            RetestLimitMode.QualifiedOnly => window.QualifiedCount >= limit,
            RetestLimitMode.UnqualifiedOnly => window.UnqualifiedCount >= limit,
            // 最新不合格重测：窗口内无记录放行；最新一条合格直接拒绝；
            // 最新一条非合格时按不合格次数是否已达上限判定。
            RetestLimitMode.LatestUnqualified => window.HasLatestRecord
                && (window.LatestIsQualified || window.UnqualifiedCount >= limit),
            _ => false,
        };
    }
}
