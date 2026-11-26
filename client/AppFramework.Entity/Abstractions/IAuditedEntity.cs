namespace AppFramework.Entity.Abstractions
{
    /// <summary>
    /// 带审计时间的实体。实现本接口后，创建时间与更新时间由数据库层在保存时自动维护，
    /// 业务代码不必再手动赋值。
    /// </summary>
    public interface IAuditedEntity
    {
        /// <summary>
        /// 创建时间。新增时若仍为默认值则自动填充
        /// </summary>
        DateTime CreateTime { get; set; }

        /// <summary>
        /// 最后更新时间。新增与修改时自动填充
        /// </summary>
        DateTime UpdateTime { get; set; }
    }
}
