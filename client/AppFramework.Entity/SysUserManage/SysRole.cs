using System.ComponentModel.DataAnnotations;
using AppFramework.Entity.Abstractions;
using AppFramework.Entity.SysUserManage.Base;

namespace AppFramework.Entity.SysUserManage
{
    public class SysRole : IEquatable<SysRole>, IAuditedEntity
    {
        [Key]
        public Guid SysRoleId { get; set; }
        public string RoleName { get; set; } = SysAutoCreatedManager.DefaultRoleName;
        public string RoleDescription { get; set; } = string.Empty;
        public DateTime CreateTime { get; set; } = DateTime.Now;
        public DateTime UpdateTime { get; set; } = DateTime.Now;
        public List<PermissionType> RolePermissions { get; set; } = [];

        public SysRole()
        {

        }

        public bool Equals(SysRole? other)
        {
            if (other is null)
            {
                return false;
            }
            if (ReferenceEquals(this, other))
            {
                return true;
            }
            return SysRoleId.Equals(other.SysRoleId)
                && string.Equals(RoleName, other.RoleName, StringComparison.Ordinal)
                && string.Equals(RoleDescription, other.RoleDescription, StringComparison.Ordinal)
                && RolePermissions.SequenceEqual(other.RolePermissions);
        }

        public override bool Equals(object? obj)
        {
            return Equals(obj as SysRole);
        }

        public override int GetHashCode()
        {
            // 必须与 Equals 保持一致：值相等的实例哈希码也要相等。
            // 旧实现返回 base.GetHashCode()（引用哈希），会让值相等的两个实例落在不同哈希桶中。
            return SysRoleId != Guid.Empty
                ? SysRoleId.GetHashCode()
                : HashCode.Combine(RoleName, RoleDescription);
        }

        public SysRole Clone()
        {
            return new SysRole
            {
                SysRoleId = this.SysRoleId,
                RoleName = this.RoleName,
                RoleDescription = this.RoleDescription,
                CreateTime = this.CreateTime,
                UpdateTime = this.UpdateTime,
                RolePermissions = [.. this.RolePermissions]
            };
        }
    }
}
