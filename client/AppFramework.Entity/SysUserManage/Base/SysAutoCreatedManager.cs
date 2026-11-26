namespace AppFramework.Entity.SysUserManage.Base
{
    public class SysAutoCreatedManager
    {
        public static string AdminUserName { get; private set; } = "admin";
        public static string OperatorUserName { get; private set; } = "操作员";
        public static string DefaultUserName { get; private set; } = "";

        public static string AdminRoleName { get; private set; } = "超级管理员";
        public static string OperatorRoleName { get; private set; } = "普通用户";
        public static string DefaultRoleName { get; private set; } = "默认角色";

        /// <summary>工程师角色名（单次密钥/扫码登录临时身份所承担的角色）。</summary>
        public static string EngineerRoleName { get; private set; } = "工程师";

        /// <summary>
        /// 用户/角色管理类权限（工程师角色不含这些，即“除用户和角色管理以外的所有权限”）。
        /// ResetPassword 归属“角色管理”区，一并排除。
        /// </summary>
        private static readonly PermissionType[] UserAndRoleManagementPermissions =
        [
            PermissionType.AddNewUser,
            PermissionType.EditUser,
            PermissionType.DeleteUser,
            PermissionType.AddNewRole,
            PermissionType.EditRole,
            PermissionType.DeleteRole,
            PermissionType.ResetPassword,
        ];

        /// <summary>
        /// 登录设置修改权限（工程师角色也排除）：临时/扫码身份不应改动默认用户、自动登录、
        /// 空用户名/空密码开关等登录安全设置。仅超级管理员（全量）可修改。
        /// </summary>
        private static readonly PermissionType[] LoginSettingEditPermissions =
        [
            PermissionType.EditLoginSetting,
        ];

        /// <summary>
        /// 工程师权限集：全量 <see cref="PermissionType"/> 去掉用户/角色管理与登录设置修改，且剔除相关页面访问。
        /// 种子与临时会话共用此集合，保证两处口径一致。
        /// </summary>
        public static PermissionType[] EngineerPermissions { get; }
            = [.. Enum.GetValues<PermissionType>().Except(UserAndRoleManagementPermissions).Except(LoginSettingEditPermissions)];

        public static bool IsSysAutoCreated(string? Name)
        {
            return Name != null &&
                (Name == AdminUserName
                || Name == OperatorUserName
                || Name == DefaultUserName
                || Name == AdminRoleName
                || Name == OperatorRoleName
                || Name == DefaultRoleName
                || Name == EngineerRoleName);
        }

        public static bool IsSysAutoCreatedAdmin(string? Name)
        {
            return Name != null &&
            (Name == AdminUserName
            || Name == AdminRoleName);
        }

        public static bool IsSysAutoCreatedOperator(string? Name)
        {
            return Name != null &&
                (Name == OperatorUserName
                || Name == OperatorRoleName);
        }
    }
}
