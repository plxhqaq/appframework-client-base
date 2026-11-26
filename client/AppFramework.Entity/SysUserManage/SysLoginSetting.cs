namespace AppFramework.Entity.SysUserManage
{
    public class SysLoginSetting
    {
        public Guid SysLoginSettingId { get; set; }

        public Guid RememberUserId { get; set; } = Guid.Empty;

        public Guid QuitUserId { get; set; } = Guid.Empty;

        public Guid DefaultUserId { get; set; } = Guid.Empty;

        public bool AutoLoginDefaultUser { get; set; } = true;

        public bool IsAutoQuit { get; set; } = true;

        public int AutoQuitSeconds { get; set; } = 1800;

        public int RememberUserDays { get; set; } = 30;

        /// <summary>允许空用户名登录（拆分后的独立开关，与空密码开关互不影响）。</summary>
        public bool IsAllowEmptyUserName { get; set; } = true;

        /// <summary>允许空密码登录（操作员等无密码账户）。</summary>
        public bool IsAllowEmptyPassword { get; set; } = true;
    }
}
