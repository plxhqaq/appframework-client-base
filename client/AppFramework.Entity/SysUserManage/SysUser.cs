using System.ComponentModel.DataAnnotations;
using AppFramework.Entity.Abstractions;
using AppFramework.Entity.SysUserManage.Base;

namespace AppFramework.Entity.SysUserManage
{
    public class SysUser : IAuditedEntity
    {
        [Key]
        public Guid SysUserId { get; set; }
        public Guid SysRoleId { get; set; } = Guid.Empty;
        public string UserName { get; set; } = SysAutoCreatedManager.DefaultUserName;
        public byte[] Password { get; set; } = [];
        public byte[] PasswordSalt { get; set; } = [];
        public string TelephoneNumber { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;
        public string Avatar { get; set; } = string.Empty;
        public string Remark { get; set; } = string.Empty;
        public string Description { get; set; } = string.Empty;
        public Guid Gavatar { get; set; } = Guid.NewGuid();
        public DateTime CreateTime { get; set; } = DateTime.Now;
        public DateTime UpdateTime { get; set; } = DateTime.Now;
        public DateTime LastLoginTime { get; set; } = DateTime.Now;
        public int LoginTimes { get; set; } = 0;
        public bool IsEnable { get; set; } = true;

        public SysUser()
        {

        }

    }
}
