namespace AppFramework.Data.Query
{
    /// <summary>
    /// 分页查询结果
    /// </summary>
    /// <typeparam name="T">数据类型</typeparam>
    public sealed class PagedResult<T>
    {
        public PagedResult(IReadOnlyList<T> items, int totalCount, int pageIndex, int pageSize)
        {
            Items = items;
            TotalCount = totalCount;
            PageIndex = pageIndex;
            PageSize = pageSize;
        }

        /// <summary>
        /// 当前页数据
        /// </summary>
        public IReadOnlyList<T> Items { get; }

        /// <summary>
        /// 满足条件的总记录数（未分页）
        /// </summary>
        public int TotalCount { get; }

        /// <summary>
        /// 当前页码，从 1 开始
        /// </summary>
        public int PageIndex { get; }

        /// <summary>
        /// 每页条数。0 表示未分页
        /// </summary>
        public int PageSize { get; }

        /// <summary>
        /// 总页数。未分页时为 1
        /// </summary>
        public int TotalPages => PageSize > 0 ? (int)Math.Ceiling(TotalCount / (double)PageSize) : 1;

        /// <summary>
        /// 是否有上一页
        /// </summary>
        public bool HasPreviousPage => PageIndex > 1;

        /// <summary>
        /// 是否有下一页
        /// </summary>
        public bool HasNextPage => PageSize > 0 && PageIndex < TotalPages;

        /// <summary>
        /// 空结果
        /// </summary>
        public static PagedResult<T> Empty(int pageIndex = 1, int pageSize = 0)
        {
            return new PagedResult<T>([], 0, pageIndex, pageSize);
        }
    }
}
