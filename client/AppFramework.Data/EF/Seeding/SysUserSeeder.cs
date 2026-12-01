using AppFramework.Core.Hash;
using AppFramework.Data.Abstractions;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;

namespace AppFramework.Data.EF.Seeding
{
    /// <summary>
    /// 系统内置用户播种器：确保管理员、操作员、匿名（空用户名）三个内置账户存在且可用。
    /// 对已存在的内置账户只做必要的自愈（重新启用、修复密码），不覆盖其它字段。
    /// </summary>
    public sealed class SysUserSeeder : ISystemDatabaseSeeder
    {
        /// <summary>
        /// 内置用户的说明文字
        /// </summary>
        public const string AutoCreatedUserDescription = "系统自动生成用户";

        /// <summary>
        /// 匿名（空用户名）账户的初始密码。属于既有约定，修改后会导致老库上该账户密码校验不一致
        /// </summary>
        public const string AnonymousUserInitialPassword = "123321";

        /// <inheritdoc />
        public int Order => SeederOrder.User;

        /// <inheritdoc />
        public string Name => "系统内置用户";

        /// <inheritdoc />
        public async Task SeedAsync(IUnitOfWork unitOfWork, CancellationToken cancellationToken = default)
        {
            IRepository<SysUser> users = unitOfWork.Repository<SysUser>();

            // 查询受变更跟踪器管理，因此对已存在账户的属性修改会在提交时自动落库，无需再调用 Update
            List<SysUser> existingUsers = await users.ToListAsync(cancellationToken).ConfigureAwait(false);
            List<SysRole> roles = await unitOfWork.Repository<SysRole>().ToListAsync(cancellationToken).ConfigureAwait(false);

            await EnsureAdministratorAsync(users, existingUsers, roles, cancellationToken).ConfigureAwait(false);
            await EnsureOperatorAsync(users, existingUsers, roles, cancellationToken).ConfigureAwait(false);
            await EnsureAnonymousUserAsync(users, existingUsers, roles, cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// 管理员：密码固定为「用户名的哈希」，若校验不通过则重新生成，保证始终可以登录
        /// </summary>
        private static async Task EnsureAdministratorAsync(
            IRepository<SysUser> users,
            List<SysUser> existingUsers,
            List<SysRole> roles,
            CancellationToken cancellationToken)
        {
            string userName = SysAutoCreatedManager.AdminUserName;
            SysUser? user = FindByName(existingUsers, userName);

            if (user is null)
            {
                byte[] salt = Argon2Helper.GenerateSalt();
                await users.AddAsync(new SysUser
                {
                    SysUserId = Guid.NewGuid(),
                    SysRoleId = FindRoleId(roles, SysAutoCreatedManager.AdminRoleName),
                    UserName = userName,
                    Description = AutoCreatedUserDescription,
                    Password = Argon2Helper.HashPassword(userName, salt),
                    PasswordSalt = salt,
                    IsEnable = true
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            user.IsEnable = true;
            if (!Argon2Helper.VerifyPassword(userName, user.PasswordSalt, user.Password))
            {
                byte[] salt = Argon2Helper.GenerateSalt();
                user.PasswordSalt = salt;
                user.Password = Argon2Helper.HashPassword(userName, salt);
            }
        }

        /// <summary>
        /// 操作员：无密码账户，密码必须保持为空
        /// </summary>
        private static async Task EnsureOperatorAsync(
            IRepository<SysUser> users,
            List<SysUser> existingUsers,
            List<SysRole> roles,
            CancellationToken cancellationToken)
        {
            string userName = SysAutoCreatedManager.OperatorUserName;
            SysUser? user = FindByName(existingUsers, userName);

            if (user is null)
            {
                await users.AddAsync(new SysUser
                {
                    SysUserId = Guid.NewGuid(),
                    SysRoleId = FindRoleId(roles, SysAutoCreatedManager.OperatorRoleName),
                    UserName = userName,
                    Description = AutoCreatedUserDescription,
                    Password = [],
                    PasswordSalt = Argon2Helper.GenerateSalt(),
                    IsEnable = true
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            user.IsEnable = true;
            if (user.Password.Length != 0)
            {
                user.Password = [];
                user.PasswordSalt = [];
            }
        }

        /// <summary>
        /// 匿名（空用户名）账户：使用固定初始密码并挂工程师角色（占位账户承接扫码/临时身份），
        /// 已存在时确保启用并把历史库上挂在无权限「默认角色」下的账户改挂工程师。
        /// </summary>
        private static async Task EnsureAnonymousUserAsync(
            IRepository<SysUser> users,
            List<SysUser> existingUsers,
            List<SysRole> roles,
            CancellationToken cancellationToken)
        {
            string userName = SysAutoCreatedManager.DefaultUserName;
            Guid engineerRoleId = FindRoleId(roles, SysAutoCreatedManager.EngineerRoleName);
            SysUser? user = FindByName(existingUsers, userName);

            if (user is null)
            {
                byte[] salt = Argon2Helper.GenerateSalt();
                await users.AddAsync(new SysUser
                {
                    SysUserId = Guid.NewGuid(),
                    SysRoleId = engineerRoleId,
                    UserName = userName,
                    Description = AutoCreatedUserDescription,
                    Password = Argon2Helper.HashPassword(AnonymousUserInitialPassword, salt),
                    PasswordSalt = salt,
                    IsEnable = true
                }, cancellationToken).ConfigureAwait(false);
                return;
            }

            user.IsEnable = true;
            if (engineerRoleId != Guid.Empty && user.SysRoleId != engineerRoleId)
            {
                user.SysRoleId = engineerRoleId;
            }
        }

        /// <summary>
        /// 按用户名精确查找。
        /// 旧实现额外要求 SysRoleId 非空，但默认角色的主键曾为 Guid.Empty，
        /// 导致该账户每次启动都被判定为「不存在」而重复插入；此处只按用户名判定。
        /// </summary>
        private static SysUser? FindByName(List<SysUser> users, string userName)
        {
            return users.Find(user => user.UserName == userName);
        }

        private static Guid FindRoleId(List<SysRole> roles, string roleName)
        {
            return roles.Find(role => role.RoleName == roleName)?.SysRoleId ?? Guid.Empty;
        }
    }
}
