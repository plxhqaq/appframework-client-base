using System.Reflection;
using AppFramework.Data.Abstractions;
using AppFramework.Data.Repository;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;

namespace AppFramework.Data.EF.Repositories
{
    /// <summary>
    /// 基于 EF Core 的仓储实现。查询与批量逻辑复用 <see cref="RepositoryBase{TEntity}"/>，
    /// 此处只补充 EF 特有的查询源与单实体写入语义。
    /// </summary>
    /// <typeparam name="TEntity">实体类型</typeparam>
    public class EfRepository<TEntity> : RepositoryBase<TEntity> where TEntity : class
    {
        private readonly DbContext _context;
        private readonly DbSet<TEntity> _set;

        private string? _defaultSortProperty;
        private bool _defaultSortPropertyResolved;

        /// <summary>
        /// 上下文按基类接收：历史库与系统库的工作单元共用本仓储实现（各自传入自己的 DbContext）。
        /// </summary>
        public EfRepository(DbContext context, IAsyncQueryExecutor executor) : base(executor)
        {
            _context = context ?? throw new ArgumentNullException(nameof(context));
            _set = context.Set<TEntity>();
        }

        /// <inheritdoc />
        /// <remarks>
        /// 返回受变更跟踪器管理的查询，与旧实现保持一致：
        /// 查出实体后直接修改属性，再由工作单元提交即可生效。
        /// </remarks>
        public override IQueryable<TEntity> Query => _set;

        /// <inheritdoc />
        public override string? DefaultSortProperty
        {
            get
            {
                if (!_defaultSortPropertyResolved)
                {
                    _defaultSortProperty = ResolvePrimaryKeyProperty();
                    _defaultSortPropertyResolved = true;
                }
                return _defaultSortProperty;
            }
        }

        /// <inheritdoc />
        public override void Add(TEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            _set.Add(entity);
        }

        /// <inheritdoc />
        /// <remarks>
        /// 服务层通常传入由 DTO 新构造出来、未被跟踪的实体，
        /// 因此先按主键定位已跟踪的实例并覆盖其字段值；定位不到时才直接附加为修改状态。
        /// </remarks>
        public override void Update(TEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);

            TEntity? tracked = FindByPrimaryKey(entity);
            if (tracked is not null)
            {
                if (!ReferenceEquals(tracked, entity))
                {
                    _context.Entry(tracked).CurrentValues.SetValues(entity);
                }
                // 同一实例的改动由变更跟踪器自动识别，无需额外标记
                return;
            }
            _set.Update(entity);
        }

        /// <inheritdoc />
        public override void Remove(TEntity entity)
        {
            ArgumentNullException.ThrowIfNull(entity);
            _set.Remove(FindByPrimaryKey(entity) ?? entity);
        }

        /// <summary>
        /// 按主键值定位实体。主键不完整、值为空或无法反射取值时返回 null，交由调用方走附加逻辑
        /// </summary>
        private TEntity? FindByPrimaryKey(TEntity entity)
        {
            IEntityType? entityType = _context.Model.FindEntityType(typeof(TEntity));
            IKey? primaryKey = entityType?.FindPrimaryKey();
            if (primaryKey is null || primaryKey.Properties.Count == 0)
            {
                return null;
            }

            object?[] keyValues = new object?[primaryKey.Properties.Count];
            for (int index = 0; index < primaryKey.Properties.Count; index++)
            {
                PropertyInfo? propertyInfo = primaryKey.Properties[index].PropertyInfo;
                if (propertyInfo is null)
                {
                    return null;
                }

                keyValues[index] = propertyInfo.GetValue(entity);
                if (keyValues[index] is null)
                {
                    return null;
                }
            }
            return _set.Find(keyValues);
        }

        private string? ResolvePrimaryKeyProperty()
        {
            IEntityType? entityType = _context.Model.FindEntityType(typeof(TEntity));
            return entityType?.FindPrimaryKey()?.Properties.FirstOrDefault()?.Name;
        }
    }
}
