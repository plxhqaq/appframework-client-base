namespace AppFramework.Entity.SysUserManage.Base
{
    public static class PermissionsExtensions
    {
        public static string Toi18nString(this PermissionType permissionType)
        {
            return EntityStatics.Localizer($"PERMISSION_{permissionType}");
        }
    }
}
