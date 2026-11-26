namespace AppFramework.Data.Abstractions
{
    /// <summary>
    /// 系统库专用播种器标记。内置角色/用户/登录设置必须实现本接口：
    /// 它们只能由系统库初始化器执行，绝不能混进历史库的播种器集合（历史库根本没有 Sys* 表）。
    /// </summary>
    public interface ISystemDatabaseSeeder : IDatabaseSeeder
    {
    }
}
