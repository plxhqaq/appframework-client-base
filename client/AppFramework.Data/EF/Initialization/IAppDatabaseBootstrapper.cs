using AppFramework.Data.Abstractions;

namespace AppFramework.Data.EF.Initialization
{
    /// <summary>
    /// 双库启动编排：把所有数据库初始化收成一个入口，供组合根在窗口创建前显式调用。
    /// 任一步失败都直接抛出、阻止进入主界面 —— 否则会出现「能进主界面但账号全空」的静默状态，
    /// 现场只看到登录失败，根本原因要翻日志才能发现。
    /// </summary>
    public interface IAppDatabaseBootstrapper
    {
        /// <summary>两个库是否都已完成初始化（幂等，重复调用直接返回）。</summary>
        bool IsInitialized { get; }

        /// <summary>按固定顺序初始化：系统库（账号）→ 历史库（历史/统计）。</summary>
        void Initialize();

        /// <summary><see cref="Initialize"/> 的异步版本。</summary>
        Task InitializeAsync(CancellationToken cancellationToken = default);
    }
}
