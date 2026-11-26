namespace AppFramework.Data.EF.Seeding
{
    /// <summary>
    /// 播种器执行顺序。存在依赖的播种器之间留出间隔，便于后续插入新的播种器
    /// </summary>
    internal static class SeederOrder
    {
        /// <summary>
        /// 角色必须先于用户，用户依赖角色主键
        /// </summary>
        public const int Role = 10;

        /// <summary>
        /// 用户必须先于登录设置，登录设置依赖用户主键
        /// </summary>
        public const int User = 20;

        /// <summary>
        /// 登录设置依赖操作员用户
        /// </summary>
        public const int LoginSetting = 30;
    }
}
