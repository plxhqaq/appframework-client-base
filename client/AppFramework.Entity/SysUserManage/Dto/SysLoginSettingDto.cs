namespace AppFramework.Entity.SysUserManage.Dto
{
    public class SysLoginSettingDto
    {
        public Guid SysLoginSettingId { get; set; }

        public SysUserDto? RememberUser { get; set; }

        public SysUserDto? QuitUser { get; set; }

        public SysUserDto DefaultUser { get; set; } = new();

        public bool IsAutoQuit { get; set; } = true;

        public int AutoQuitSeconds { get; set; } = 1800;

        public int RememberUserDays { get; set; } = 30;

        public bool AutoLoginDefaultUser { get; set; } = true;

        /// <summary>允许空用户名登录（与空密码开关互不影响）。</summary>
        public bool IsAllowEmptyUserName { get; set; } = true;

        /// <summary>允许空密码登录（操作员等无密码账户）。</summary>
        public bool IsAllowEmptyPassword { get; set; } = true;

        public SysLoginSetting ToSysLoginSetting()
        {
            return new SysLoginSetting
            {
                SysLoginSettingId = SysLoginSettingId,
                RememberUserId = RememberUser?.SysUserId ?? Guid.Empty,
                QuitUserId = QuitUser?.SysUserId ?? Guid.Empty,
                DefaultUserId = DefaultUser.SysUserId,
                AutoLoginDefaultUser = AutoLoginDefaultUser,
                IsAutoQuit = IsAutoQuit,
                AutoQuitSeconds = AutoQuitSeconds,
                RememberUserDays = RememberUserDays,
                IsAllowEmptyUserName = IsAllowEmptyUserName,
                IsAllowEmptyPassword = IsAllowEmptyPassword,
            };
        }

        public SysLoginSettingDto Clone()
        {
            return new SysLoginSettingDto()
            {
                SysLoginSettingId = SysLoginSettingId,
                RememberUser = RememberUser,
                QuitUser = QuitUser,
                DefaultUser = DefaultUser,
                IsAutoQuit = IsAutoQuit,
                AutoQuitSeconds = AutoQuitSeconds,
                RememberUserDays = RememberUserDays,
                AutoLoginDefaultUser = AutoLoginDefaultUser,
                IsAllowEmptyUserName = IsAllowEmptyUserName,
                IsAllowEmptyPassword = IsAllowEmptyPassword
            };
        }

    }
}
