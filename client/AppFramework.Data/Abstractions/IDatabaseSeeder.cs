namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 数据库种子数据播种器。每个播种器只负责一类初始数据，
    /// 由 <see cref="IDatabaseInitializer"/> 按 <see cref="Order"/> 依次执行。
    /// 实现必须是幂等的：重复执行不得产生重复数据，因为连接配置变更后会被重新执行。
    /// </summary>
    public interface IDatabaseSeeder
    {
        /// <summary>
        /// 执行顺序，数值小的先执行。存在先后依赖时建议留出间隔（如 10 / 20 / 30）
        /// </summary>
        int Order { get; }

        /// <summary>
        /// 播种器名称，用于日志
        /// </summary>
        string Name { get; }

        /// <summary>
        /// 在给定的工作单元中写入种子数据。
        /// 无需在此提交，初始化器会在每个播种器执行完后统一提交，
        /// 以便后一个播种器能查到前一个写入的数据。
        /// </summary>
        /// <param name="unitOfWork">工作单元</param>
        /// <param name="cancellationToken">取消令牌</param>
        Task SeedAsync(IUnitOfWork unitOfWork, CancellationToken cancellationToken = default);
    }
}
