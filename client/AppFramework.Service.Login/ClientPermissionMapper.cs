using AppFramework.Communication.Server.Compatibility;
using AppFramework.Entity.SysUserManage.Base;
using Platform.Contracts.Permissions;

namespace AppFramework.Service.Login;

/// <summary>
/// 平台权限码 → 客户端 <see cref="PermissionType"/> 的映射。
/// 映射表本身是跨仓库契约（<see cref="ClientPermissionManifestCatalog"/>），这里只做翻译，不新增判据。
/// </summary>
public static class ClientPermissionMapper
{
    /// <summary>
    /// 把平台授予的权限码翻译为客户端枚举成员：通配符 <c>*</c> 视为全量
    /// （含此后新增的成员），未登记/未知权限码忽略，结果去重。
    /// </summary>
    public static IReadOnlyList<PermissionType> ToPermissionTypes(IEnumerable<string>? grantedCodes)
    {
        if (grantedCodes is null)
        {
            return [];
        }

        HashSet<string> codes = grantedCodes as HashSet<string> ?? new HashSet<string>(grantedCodes, StringComparer.Ordinal);
        if (codes.Contains(PermissionCatalog.Wildcard))
        {
            return Enum.GetValues<PermissionType>();
        }

        var types = new List<PermissionType>();
        var seen = new HashSet<PermissionType>();
        foreach (string code in codes)
        {
            if (!ClientPermissionManifestCatalog.CodeToTypes.TryGetValue(code, out IReadOnlyList<string>? names))
            {
                continue;
            }

            foreach (string name in names)
            {
                if (Enum.TryParse(name, out PermissionType type) && seen.Add(type))
                {
                    types.Add(type);
                }
            }
        }

        return types;
    }
}
