namespace AppFramework.Data.Query
{
    /// <summary>
    /// 分页与排序请求。
    /// <see cref="SortBy"/> 使用实体属性名，便于界面表格直接把列名传进来。
    /// </summary>
    public sealed class PagedRequest
    {
        /// <summary>
        /// 页码，从 1 开始。小于 1 时按 1 处理
        /// </summary>
        public int PageIndex { get; set; } = 1;

        /// <summary>
        /// 每页条数。小于等于 0 表示不分页，返回全部数据
        /// </summary>
        public int PageSize { get; set; } = 30;

        /// <summary>
        /// 排序属性名。为空时使用实体主键排序
        /// </summary>
        public string? SortBy { get; set; }

        /// <summary>
        /// 排序方向
        /// </summary>
        public SortDirection SortDirection { get; set; } = SortDirection.Ascending;

        /// <summary>
        /// 归一化后的页码
        /// </summary>
        public int NormalizedPageIndex => PageIndex < 1 ? 1 : PageIndex;

        /// <summary>
        /// 是否分页
        /// </summary>
        public bool IsPaged => PageSize > 0;

        /// <summary>
        /// 需要跳过的记录数
        /// </summary>
        public int SkipCount => (NormalizedPageIndex - 1) * PageSize;
    }
}
