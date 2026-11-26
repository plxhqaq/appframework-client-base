using AppFramework.Data.Abstractions;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;

namespace AppFramework.Data.EF.Seeding
{
    /// <summary>
    /// 登录设置播种器：确保库中存在唯一一条登录设置记录，
    /// 并把默认用户与退出用户指向操作员账户。已存在记录时不做任何修改。
    /// </summary>
    public sealed class SysLoginSettingSeeder : ISystemDatabaseSeeder
    {
        /// <inheritdoc />
        public int Order => SeederOrder.LoginSetting;

        /// <inheritdoc />
        public string Name => "登录设置";

        /// <inheritdoc />
        public async Task SeedAsync(IUnitOfWork unitOfWork, CancellationToken cancellationToken = default)
        {
            IRepository<SysLoginSetting> settings = unitOfWork.Repository<SysLoginSetting>();
            if (await settings.CountAsync(cancellationToken).ConfigureAwait(false) > 0)
            {
                return;
            }

            List<SysUser> users = await unitOfWork.Repository<SysUser>().ToListAsync(cancellationToken).ConfigureAwait(false);
            Guid operatorId = users.Find(user => user.UserName == SysAutoCreatedManager.OperatorUserName)?.SysUserId ?? Guid.Empty;

            await settings.AddAsync(new SysLoginSetting
            {
                // 旧实现未赋主键，导致这条唯一记录的主键为 Guid.Empty；此处显式生成
                SysLoginSettingId = Guid.NewGuid(),
                DefaultUserId = operatorId,
                QuitUserId = operatorId
            }, cancellationToken).ConfigureAwait(false);
        }
    }
}
