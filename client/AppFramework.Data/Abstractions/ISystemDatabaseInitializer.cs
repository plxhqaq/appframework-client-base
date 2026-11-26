namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 系统库初始化器（建表 + 内置角色/用户/登录设置播种）。
    /// 与历史库的 <see cref="IDatabaseInitializer"/> 分开注册，避免把一个库的播种器跑进另一个库。
    /// </summary>
    public interface ISystemDatabaseInitializer : IDatabaseInitializer
    {
    }
}
