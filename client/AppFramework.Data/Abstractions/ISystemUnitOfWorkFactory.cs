namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 系统库（用户/角色/登录设置）的工作单元工厂。
    /// 与历史库的 <see cref="IUnitOfWorkFactory"/> 是<b>两个独立注册</b>，实现类型不同（各自创建
    /// <c>SystemDbContext</c> / <c>AppDbContext</c>）。用一个接口区分，是为了让「谁连哪个库」在构造函数签名上
    /// 就一目了然——账号服务注入错的工厂会在编译期暴露，而不是运行时把用户写进历史库。
    /// </summary>
    public interface ISystemUnitOfWorkFactory : IUnitOfWorkFactory
    {
    }
}
