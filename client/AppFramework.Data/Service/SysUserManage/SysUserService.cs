using AppFramework.Core.Internationalization;
using AppFramework.Data.Abstractions;
using AppFramework.Data.Service.Base;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;

namespace AppFramework.Data.Service.SysUserManage
{
    /// <summary>
    /// 系统用户、角色与登录设置服务。
    /// 数据落在<b>系统库</b>（<c>%LocalAppData%\AppFramework\System\AppSystem.db</c>），
    /// 不跟应用安装目录走：卸载/升级/换盘符都不会影响账号。
    /// 每次操作通过 <see cref="ISystemUnitOfWorkFactory"/> 取得独立的工作单元，用完即释放，
    /// 因此本服务可以安全地注册为单例并被多线程调用。
    /// 内置角色、内置用户与登录设置的初始数据由系统库的种子播种器负责，不在本服务中处理；
    /// <see cref="CreateTime"/> / <see cref="UpdateTime"/> 由数据库层自动维护。
    /// </summary>
    public class SysUserService : ISysUserService
    {
        private readonly ISystemUnitOfWorkFactory _unitOfWorkFactory;
        private readonly ISystemDatabaseInitializer _databaseInitializer;

        public SysUserService(ISystemUnitOfWorkFactory unitOfWorkFactory, ISystemDatabaseInitializer databaseInitializer)
        {
            _unitOfWorkFactory = unitOfWorkFactory ?? throw new ArgumentNullException(nameof(unitOfWorkFactory));
            _databaseInitializer = databaseInitializer ?? throw new ArgumentNullException(nameof(databaseInitializer));
        }

        #region 用户

        /// <inheritdoc />
        public ServiceOperateResult<bool> VerifySysUser(string userName, string password, out SysUserDto? sysUserDto)
        {
            ServiceOperateResult<List<SysUserDto>> queryResult = QuerySysUsers(userName);
            if (!queryResult.IsSuccess)
            {
                sysUserDto = null;
                return ServiceOperateResult<bool>.Failure(queryResult.Message, queryResult.Exception);
            }

            sysUserDto = queryResult.Data.Find(user => user.VerifyPassword(password));
            return ServiceOperateResult<bool>.Success(sysUserDto is not null);
        }

        /// <inheritdoc />
        public ServiceOperateResult<int> InsertSysUsers(List<SysUserDto> sysUsers)
        {
            ArgumentNullException.ThrowIfNull(sysUsers);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IRepository<SysUser> users = unitOfWork.Repository<SysUser>();
                foreach (SysUserDto userDto in sysUsers)
                {
                    users.Add(userDto.ToSysUser());
                }
                return ServiceOperateResult<int>.Success(unitOfWork.SaveChanges());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<int> UpdateSysUsers(List<SysUserDto> sysUsers)
        {
            ArgumentNullException.ThrowIfNull(sysUsers);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IRepository<SysUser> users = unitOfWork.Repository<SysUser>();
                foreach (SysUserDto userDto in sysUsers)
                {
                    users.Update(userDto.ToSysUser());
                }
                return ServiceOperateResult<int>.Success(unitOfWork.SaveChanges());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<int> DeleteSysUsers(List<SysUserDto> sysUsers)
        {
            ArgumentNullException.ThrowIfNull(sysUsers);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IRepository<SysUser> users = unitOfWork.Repository<SysUser>();
                foreach (SysUserDto userDto in sysUsers)
                {
                    users.Remove(userDto.ToSysUser());
                }
                return ServiceOperateResult<int>.Success(unitOfWork.SaveChanges());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<List<SysUserDto>> QuerySysUsers(string? UserName = null, SysRole? sysRole = null)
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();

                // 左连接角色，未分配角色的用户也要返回（角色为空的 SysRole 实例）
                IQueryable<SysUserDto> query = unitOfWork.Query<SysUser>()
                    .GroupJoin(
                        unitOfWork.Query<SysRole>(),
                        user => user.SysRoleId,
                        role => role.SysRoleId,
                        (user, roles) => new { user, roles })
                    .SelectMany(
                        combined => combined.roles.DefaultIfEmpty(),
                        (combined, role) => new SysUserDto
                        {
                            SysUserId = combined.user.SysUserId,
                            SysRole = role ?? new SysRole(),
                            UserName = combined.user.UserName,
                            Password = combined.user.Password,
                            PasswordSalt = combined.user.PasswordSalt,
                            TelephoneNumber = combined.user.TelephoneNumber,
                            Email = combined.user.Email,
                            Avatar = combined.user.Avatar,
                            Gavatar = combined.user.Gavatar,
                            Description = combined.user.Description,
                            Remark = combined.user.Remark,
                            LoginTimes = combined.user.LoginTimes,
                            LastLoginTime = combined.user.LastLoginTime,
                            CreateTime = combined.user.CreateTime,
                            UpdateTime = combined.user.UpdateTime,
                            IsEnable = combined.user.IsEnable
                        });

                // 空用户名是内置匿名账户的合法值，因此这里只判断 null，不能用 IsNullOrEmpty
                if (UserName is not null)
                {
                    query = query.Where(dto => dto.UserName == UserName);
                }
                if (sysRole is not null)
                {
                    Guid roleId = sysRole.SysRoleId;
                    query = query.Where(dto => dto.SysRole != null && dto.SysRole.SysRoleId == roleId);
                }

                return ServiceOperateResult<List<SysUserDto>>.Success(query.ToList());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<List<SysUserDto>>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<List<SysUserDto>> QueryNoPasswordSysUsers()
        {
            ServiceOperateResult<List<SysUserDto>> queryResult = QuerySysUsers();
            if (!queryResult.IsSuccess)
            {
                return ServiceOperateResult<List<SysUserDto>>.Failure(queryResult.Message, queryResult.Exception);
            }

            return ServiceOperateResult<List<SysUserDto>>.Success(
                [.. queryResult.Data.Where(user => user.Password.Length == 0)]);
        }

        #endregion

        #region 角色

        /// <inheritdoc />
        public ServiceOperateResult<int> InsertSysRoles(List<SysRole> sysRoles)
        {
            ArgumentNullException.ThrowIfNull(sysRoles);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IRepository<SysRole> roles = unitOfWork.Repository<SysRole>();
                foreach (SysRole role in sysRoles)
                {
                    roles.Add(role);
                }
                return ServiceOperateResult<int>.Success(unitOfWork.SaveChanges());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<int> UpdateSysRoles(List<SysRole> sysRoles)
        {
            ArgumentNullException.ThrowIfNull(sysRoles);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IRepository<SysRole> roles = unitOfWork.Repository<SysRole>();
                foreach (SysRole role in sysRoles)
                {
                    roles.Update(role);
                }
                return ServiceOperateResult<int>.Success(unitOfWork.SaveChanges());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<int> DeleteSysRoles(List<SysRole> sysRoles)
        {
            ArgumentNullException.ThrowIfNull(sysRoles);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IRepository<SysRole> roles = unitOfWork.Repository<SysRole>();
                foreach (SysRole role in sysRoles)
                {
                    roles.Remove(role);
                }
                return ServiceOperateResult<int>.Success(unitOfWork.SaveChanges());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<List<SysRole>> QuerySysRoles()
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                return ServiceOperateResult<List<SysRole>>.Success(unitOfWork.Repository<SysRole>().ToList());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<List<SysRole>>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<bool> IsSysRoleUsing(string? roleName)
        {
            if (roleName is null)
            {
                return ServiceOperateResult<bool>.Success(false);
            }

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();

                List<Guid> roleIds = unitOfWork.Query<SysRole>()
                    .Where(role => role.RoleName == roleName)
                    .Select(role => role.SysRoleId)
                    .ToList();

                // 与旧实现一致：同名角色不唯一时视为不可判定，返回 false
                if (roleIds.Count != 1)
                {
                    return ServiceOperateResult<bool>.Success(false);
                }

                Guid roleId = roleIds[0];
                bool inUse = unitOfWork.Query<SysUser>().Any(user => user.SysRoleId == roleId);
                return ServiceOperateResult<bool>.Success(inUse);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<bool>.FromException(ex);
            }
        }

        #endregion

        #region 登录设置

        /// <inheritdoc />
        public ServiceOperateResult<SysLoginSettingDto> QuerySysLoginSetting()
        {
            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                SysLoginSetting? setting = unitOfWork.Repository<SysLoginSetting>().Query.FirstOrDefault();

                if (setting is null)
                {
                    // 初始数据缺失（例如库文件被替换或删除），重新播种后仍按失败返回，与旧实现一致
                    Reseed();
                    return ServiceOperateResult<SysLoginSettingDto>.Failure(LanguageManager.Instance["SY_LoginSettingNoneError"]);
                }

                SysLoginSettingDto dto = new()
                {
                    SysLoginSettingId = setting.SysLoginSettingId,
                    AutoLoginDefaultUser = setting.AutoLoginDefaultUser,
                    AutoQuitSeconds = setting.AutoQuitSeconds,
                    IsAutoQuit = setting.IsAutoQuit,
                    RememberUserDays = setting.RememberUserDays,
                    IsAllowEmptyUserName = setting.IsAllowEmptyUserName,
                    IsAllowEmptyPassword = setting.IsAllowEmptyPassword
                };

                ServiceOperateResult<List<SysUserDto>> usersResult = QuerySysUsers();
                if (!usersResult.IsSuccess)
                {
                    return ServiceOperateResult<SysLoginSettingDto>.Failure(usersResult.Message, usersResult.Exception);
                }

                List<SysUserDto> users = usersResult.Data;
                dto.RememberUser = users.Find(user => user.SysUserId == setting.RememberUserId);
                dto.QuitUser = users.Find(user => user.SysUserId == setting.QuitUserId);
                dto.DefaultUser = users.Find(user => user.SysUserId == setting.DefaultUserId)
                    ?? users.Find(user => user.UserName == SysAutoCreatedManager.OperatorUserName)
                    ?? ReseedAndFindOperator();

                return ServiceOperateResult<SysLoginSettingDto>.Success(dto);
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<SysLoginSettingDto>.FromException(ex);
            }
        }

        /// <inheritdoc />
        public ServiceOperateResult<int> UpdateSysLoginSetting(SysLoginSettingDto sysLoginSetting)
        {
            ArgumentNullException.ThrowIfNull(sysLoginSetting);

            try
            {
                using IUnitOfWork unitOfWork = _unitOfWorkFactory.Create();
                IRepository<SysLoginSetting> settings = unitOfWork.Repository<SysLoginSetting>();
                SysLoginSetting? existing = settings.Query.FirstOrDefault();

                if (existing is null)
                {
                    Reseed();
                    return ServiceOperateResult<int>.Failure(LanguageManager.Instance["SY_LoginSettingNoneError"]);
                }

                SysLoginSetting entity = sysLoginSetting.ToSysLoginSetting();
                entity.SysLoginSettingId = existing.SysLoginSettingId;
                settings.Update(entity);

                return ServiceOperateResult<int>.Success(unitOfWork.SaveChanges());
            }
            catch (Exception ex)
            {
                return ServiceOperateResult<int>.FromException(ex);
            }
        }

        /// <summary>
        /// 重新播种后再取一次操作员账户。用于默认用户已指向不存在的账户时的自愈
        /// </summary>
        private SysUserDto ReseedAndFindOperator()
        {
            Reseed();

            ServiceOperateResult<List<SysUserDto>> usersResult = QuerySysUsers();
            if (!usersResult.IsSuccess)
            {
                return new SysUserDto();
            }
            return usersResult.Data.Find(user => user.UserName == SysAutoCreatedManager.OperatorUserName) ?? new SysUserDto();
        }

        private void Reseed()
        {
            _databaseInitializer.Reseed();
        }

        #endregion
    }
}
