namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 数据库初始化器。负责在应用启动时确保数据库结构就绪并写入种子数据。
    /// 与旧实现把 <c>EnsureCreated()</c> 写在 DbContext 构造函数、
    /// 把种子数据写在服务构造函数中不同，此处把两件事都显式化并集中编排。
    /// </summary>
    public interface IDatabaseInitializer
    {
        /// <summary>
        /// 当前连接配置下是否已完成初始化
        /// </summary>
        bool IsInitialized { get; }

        /// <summary>
        /// 初始化数据库：确保结构存在并执行全部播种器。
        /// 幂等，同一连接配置下只会真正执行一次；连接配置变更后会自动重新执行。
        /// </summary>
        void Initialize();

        /// <summary>
        /// <see cref="Initialize"/> 的异步版本
        /// </summary>
        Task InitializeAsync(CancellationToken cancellationToken = default);

        /// <summary>
        /// 只重新执行播种器，不检查数据库结构。
        /// 用于运行时发现初始数据缺失（例如登录设置记录被删除）时的自愈。
        /// </summary>
        void Reseed();

        /// <summary>
        /// <see cref="Reseed"/> 的异步版本
        /// </summary>
        Task ReseedAsync(CancellationToken cancellationToken = default);
    }
}
