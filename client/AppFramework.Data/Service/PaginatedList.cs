using AppFramework.Data.Query;

namespace AppFramework.Data.Service
{
    /// <summary>
    /// 分页结果列表。继承 <see cref="List{T}"/> 以便界面直接绑定当前页数据，
    /// 同时携带分页元信息。
    /// </summary>
    /// <typeparam name="T">数据类型</typeparam>
    public class PaginatedList<T> : List<T>
    {
        public PaginatedList(List<T> items, int totalCount, int pageIndex, int pageSize)
        {
            PageIndex = pageIndex < 1 ? 1 : pageIndex;
            PageSize = pageSize;
            TotalCounts = totalCount;
            TotalPages = pageSize > 0 ? (int)Math.Ceiling(totalCount / (double)pageSize) : 1;
            AddRange(items);
        }

        /// <summary>
        /// 满足条件的总记录数
        /// </summary>
        public int TotalCounts { get; }

        /// <summary>
        /// 当前页码，从 1 开始
        /// </summary>
        public int PageIndex { get; }

        /// <summary>
        /// 每页条数
        /// </summary>
        public int PageSize { get; }

        /// <summary>
        /// 总页数
        /// </summary>
        public int TotalPages { get; }

        public bool HasPreviousPage => PageIndex > 1;

        public bool HasNextPage => PageIndex < TotalPages;

        /// <summary>
        /// 由数据库层的分页结果构造
        /// </summary>
        public static PaginatedList<T> From(PagedResult<T> pagedResult)
        {
            ArgumentNullException.ThrowIfNull(pagedResult);
            return new PaginatedList<T>([.. pagedResult.Items], pagedResult.TotalCount, pagedResult.PageIndex, pagedResult.PageSize);
        }
    }
}
