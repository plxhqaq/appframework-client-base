using System.Linq.Expressions;
using System.Reflection;

namespace AppFramework.Data.Query
{
    /// <summary>
    /// 按属性名构建排序。使用表达式树而非反射取值，
    /// 因此可以被 EF Core 翻译成 SQL 的 ORDER BY，不会退化为客户端排序。
    /// </summary>
    internal static class SortExpressionBuilder
    {
        /// <summary>
        /// 对查询应用排序
        /// </summary>
        /// <typeparam name="TEntity">实体类型</typeparam>
        /// <param name="query">源查询</param>
        /// <param name="propertyName">排序属性名，支持 "OrderInfo.ProjectName" 形式的嵌套属性；为空时使用 <paramref name="fallbackPropertyName"/></param>
        /// <param name="direction">排序方向</param>
        /// <param name="fallbackPropertyName">属性名为空时的回退属性（通常是主键）</param>
        /// <exception cref="ArgumentException">未指定排序字段，或属性不存在时抛出，避免静默地不排序</exception>
        public static IOrderedQueryable<TEntity> Apply<TEntity>(
            IQueryable<TEntity> query,
            string? propertyName,
            SortDirection direction,
            string? fallbackPropertyName = null)
        {
            string sortProperty = string.IsNullOrWhiteSpace(propertyName) ? fallbackPropertyName ?? string.Empty : propertyName.Trim();
            if (sortProperty.Length == 0)
            {
                throw new ArgumentException($"未指定排序字段，且无法确定 {typeof(TEntity).Name} 的默认排序字段");
            }

            ParameterExpression parameter = Expression.Parameter(typeof(TEntity), "entity");
            Expression access = parameter;
            foreach (string segment in sortProperty.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                PropertyInfo property = access.Type.GetProperty(segment)
                    ?? throw new ArgumentException($"实体 {typeof(TEntity).Name} 不存在名为 '{segment}' 的属性（排序字段 '{sortProperty}'）");
                access = Expression.Property(access, property);
            }

            // 统一转换为 object，使值类型与引用类型都能使用同一个 keySelector 签名
            Expression<Func<TEntity, object>> keySelector = Expression.Lambda<Func<TEntity, object>>(
                Expression.Convert(access, typeof(object)),
                parameter);

            return direction == SortDirection.Descending
                ? query.OrderByDescending(keySelector)
                : query.OrderBy(keySelector);
        }
    }
}
