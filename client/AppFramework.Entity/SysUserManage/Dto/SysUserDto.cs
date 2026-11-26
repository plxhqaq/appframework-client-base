using AppFramework.Entity.SysUserManage.Base;

namespace AppFramework.Entity.SysUserManage.Dto
{
    public class SysUserDto : IEquatable<SysUserDto>
    {
        public Guid SysUserId { get; set; }
        private SysRole? _sysRole;
        /// <summary>角色：get 永不返回 null（字段为 null 时就地回补空 SysRole），防止绕过构造函数的创建路径与赋值 null 触发 Equals/ShowRoleName/ToString/Clone 空引用。</summary>
        public SysRole SysRole
        {
            get => _sysRole ??= new SysRole();
            set => _sysRole = value ?? new SysRole();
        }
        public string UserName { get; set; } = SysAutoCreatedManager.DefaultUserName;
        public byte[] Password { get; set; } = [];
        public byte[] PasswordSalt { get; set; } = [];
        public string TelephoneNumber { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Avatar { get; set; } = string.Empty;
        /// <summary>
        /// 备注
        /// </summary>
        public string Remark { get; set; } = string.Empty;
        /// <summary>
        /// 描述
        /// </summary>
        public string Description { get; set; } = string.Empty;
        public Guid Gavatar { get; set; } = Guid.NewGuid();
        public DateTime CreateTime { get; set; } = DateTime.Now;
        public DateTime UpdateTime { get; set; } = DateTime.Now;
        public DateTime LastLoginTime { get; set; } = DateTime.Now;
        public int LoginTimes { get; set; } = 0;
        public bool IsEnable { get; set; } = true;

        public SysUserDto()
        {

        }

        public string AvatarPath
        {
            get => string.IsNullOrEmpty(Avatar) ? Gavatar.ToString() : Avatar;
        }
        public string ShowUserName
        {
            get => string.IsNullOrEmpty(UserName) ? EntityStatics.Localizer("SY_DefaultUserName") : UserName;
            set => UserName = value;
        }
        public string ShowRoleName
        {
            get => SysRole.RoleName;
            set => SysRole.RoleName = value;
        }

        public bool Equals(SysUserDto? other)
        {
            if (other is null)
                return false;
            if (ReferenceEquals(this, other))
                return true;
            return SysUserId.Equals(other.SysUserId)
                && UserName.Equals(other.UserName)
                && SysRole.Equals(other.SysRole)
                && TelephoneNumber.Equals(other.TelephoneNumber)
                && Email.Equals(other.Email)
                && Avatar.Equals(other.Avatar)
                && Description.Equals(other.Description)
                && Gavatar.Equals(other.Gavatar)
                && IsEnable.Equals(other.IsEnable);
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as SysUserDto);
        }

        public override int GetHashCode()
        {
            return SysUserId.GetHashCode();
        }

        public SysUser ToSysUser()
        {
            return new SysUser
            {
                SysUserId = SysUserId,
                SysRoleId = SysRole?.SysRoleId ?? Guid.Empty,
                UserName = UserName,
                Password = Password,
                PasswordSalt = PasswordSalt,
                TelephoneNumber = TelephoneNumber,
                Email = Email,
                Avatar = Avatar,
                Gavatar = Gavatar,
                Description = Description,
                Remark = Remark,
                CreateTime = CreateTime,
                UpdateTime = UpdateTime,
                LastLoginTime = LastLoginTime,
                LoginTimes = LoginTimes,
                IsEnable = IsEnable,
            };
        }

        public SysUserDto Clone()
        {
            return new SysUserDto
            {
                SysUserId = SysUserId,
                SysRole = SysRole.Clone(),
                UserName = UserName,
                Password = Password,
                PasswordSalt = PasswordSalt,
                TelephoneNumber = TelephoneNumber,
                Email = Email,
                Avatar = Avatar,
                Gavatar = Gavatar,
                Description = Description,
                Remark = Remark,
                CreateTime = CreateTime,
                UpdateTime = UpdateTime,
                LastLoginTime = LastLoginTime,
                LoginTimes = LoginTimes,
                IsEnable = IsEnable,
            };
        }

        public override string ToString()
        {
            return $"{UserName}:{SysRole.RoleName}:{SysRole.RoleDescription}";
        }

        /// <summary>
        /// 验证密码
        /// </summary>
        /// <param name="input"></param>
        /// <returns></returns>
        public bool VerifyPassword(string input)
        {
            if (input.Equals(string.Empty))
            {
                return Password.SequenceEqual([]);
            }
            else
            {
                return EntityStatics.PasswordVerifier(input, PasswordSalt, Password);
            }
        }
    }
}
