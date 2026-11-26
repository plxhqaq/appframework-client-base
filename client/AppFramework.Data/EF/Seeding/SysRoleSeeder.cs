using AppFramework.Data.Abstractions;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;

namespace AppFramework.Data.EF.Seeding
{
    /// <summary>
    /// 系统内置角色播种器：确保超级管理员、普通用户、默认角色三个内置角色存在。
    /// 已存在同名角色时一般不做修改；超级管理员/工程师/普通用户（操作员）为平台托管角色，
    /// 其权限每次启动同步（操作员只保留首页复位与报警解除，绝不带设备调试）。
    /// </summary>
    public sealed class SysRoleSeeder : ISystemDatabaseSeeder
    {
        /// <summary>
        /// 内置角色的说明文字
        /// </summary>
        public const string AutoCreatedRoleDescription = "系统自动生成角色";

        /// <summary>
        /// 普通用户（操作员）角色默认拥有的权限
        /// </summary>
        private static readonly PermissionType[] OperatorPermissions =
        [
            PermissionType.ResetButton,
            PermissionType.UnlockAlarmDialog
        ];

        /// <inheritdoc />
        public int Order => SeederOrder.Role;

        /// <inheritdoc />
        public string Name => "系统内置角色";

        /// <inheritdoc />
        public async Task SeedAsync(IUnitOfWork unitOfWork, CancellationToken cancellationToken = default)
        {
            IRepository<SysRole> roles = unitOfWork.Repository<SysRole>();
            List<SysRole> existing = await roles.ToListAsync(cancellationToken).ConfigureAwait(false);

            // 超级管理员拥有全部权限
            await EnsureRoleAsync(roles, existing, SysAutoCreatedManager.AdminRoleName, [.. Enum.GetValues<PermissionType>()], cancellationToken)
                .ConfigureAwait(false);

            // 超级管理员角色始终为全量权限：新增权限枚举后自动补齐，无需手工配置
            SyncAdminRolePermissions(existing);

            // 工程师角色：除用户/角色管理外的全部权限（新增非管理类权限后自动补齐）
            await EnsureRoleAsync(roles, existing, SysAutoCreatedManager.EngineerRoleName, SysAutoCreatedManager.EngineerPermissions, cancellationToken)
                .ConfigureAwait(false);
            SyncEngineerRolePermissions(existing);

            await EnsureRoleAsync(roles, existing, SysAutoCreatedManager.OperatorRoleName, OperatorPermissions, cancellationToken)
                .ConfigureAwait(false);
            SyncOperatorRolePermissions(existing);

            await EnsureRoleAsync(roles, existing, SysAutoCreatedManager.DefaultRoleName, [], cancellationToken)
                .ConfigureAwait(false);
        }

        /// <summary>
        /// 同步超级管理员角色权限为全量枚举。
        /// EnsureRoleAsync 对已存在角色不做修改，导致后续新增的权限枚举不会自动进入管理员角色；
        /// 此处显式补齐，保证管理员永远全权（查询受变更跟踪器管理，属性修改在提交时自动落库）。
        /// </summary>
        private static void SyncAdminRolePermissions(List<SysRole> existing)
        {
            SysRole? adminRole = existing.Find(role => role.RoleName == SysAutoCreatedManager.AdminRoleName);
            if (adminRole is null)
            {
                return;
            }

            PermissionType[] allPermissions = [.. Enum.GetValues<PermissionType>()];
            if (!adminRole.RolePermissions.OrderBy(x => x).SequenceEqual(allPermissions.OrderBy(x => x)))
            {
                adminRole.RolePermissions = [.. allPermissions];
            }
        }

        /// <summary>
        /// 同步工程师角色权限为“全量减用户/角色管理”。与 <see cref="SyncAdminRolePermissions"/> 同口径，
        /// 保证后续新增的非管理类权限自动纳入工程师角色，无需手工配置（查询受变更跟踪器管理，属性修改提交时落库）。
        /// </summary>
        private static void SyncEngineerRolePermissions(List<SysRole> existing)
        {
            SysRole? engineerRole = existing.Find(role => role.RoleName == SysAutoCreatedManager.EngineerRoleName);
            if (engineerRole is null)
            {
                return;
            }

            PermissionType[] engineerPermissions = SysAutoCreatedManager.EngineerPermissions;
            if (!engineerRole.RolePermissions.OrderBy(x => x).SequenceEqual(engineerPermissions.OrderBy(x => x)))
            {
                engineerRole.RolePermissions = [.. engineerPermissions];
            }
        }

        /// <summary>
        /// 同步操作员角色权限：旧库播种的「普通用户」曾带设备调试，必须在升级后收回；
        /// 口径固定为首页复位 + 报警解除，与平台操作员预设一致（伺服压机分支也不放宽）。
        /// </summary>
        private static void SyncOperatorRolePermissions(List<SysRole> existing)
        {
            SysRole? operatorRole = existing.Find(role => role.RoleName == SysAutoCreatedManager.OperatorRoleName);
            if (operatorRole is null)
            {
                return;
            }

            if (!operatorRole.RolePermissions.OrderBy(x => x).SequenceEqual(OperatorPermissions.OrderBy(x => x)))
            {
                operatorRole.RolePermissions = [.. OperatorPermissions];
            }
        }

        private static async Task EnsureRoleAsync(
            IRepository<SysRole> roles,
            List<SysRole> existing,
            string roleName,
            IReadOnlyList<PermissionType> permissions,
            CancellationToken cancellationToken)
        {
            if (existing.Any(role => role.RoleName == roleName))
            {
                return;
            }

            // 主键显式赋值：旧实现在创建默认角色时未赋值，导致主键为 Guid.Empty，
            // 进而让挂在该角色下的用户无法被后续启动识别
            await roles.AddAsync(new SysRole
            {
                SysRoleId = Guid.NewGuid(),
                RoleName = roleName,
                RoleDescription = AutoCreatedRoleDescription,
                RolePermissions = [.. permissions]
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
