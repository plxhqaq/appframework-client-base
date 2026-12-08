namespace AppFramework.Core.Config.Model.Base
{
    /// <summary>
    /// 重测限制模式：决定窗口内按哪些测试次数做上限判定。
    /// </summary>
    public enum RetestLimitMode
    {
        /// <summary>全部重测：窗口内该码的测试总次数达到限制次数即拒绝。</summary>
        All = 0,

        /// <summary>仅合格重测：窗口内该码的合格次数达到限制次数即拒绝。</summary>
        QualifiedOnly = 1,

        /// <summary>仅不合格重测：窗口内该码的不合格次数达到限制次数即拒绝。</summary>
        UnqualifiedOnly = 2,

        /// <summary>最新不合格重测：窗口内最新一条为合格即拒绝；为不合格时按不合格次数达到限制次数拒绝。</summary>
        LatestUnqualified = 3,
    }
}
