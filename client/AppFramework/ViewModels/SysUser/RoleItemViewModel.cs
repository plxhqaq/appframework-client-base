using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.SysUser
{
    /// <summary>
    /// 角色列表行视图模型：包装 <see cref="SysRole"/> 并提供行内操作按钮的响应式权限属性
    /// （替代旧的 XAML 权限转换器 + MultiBinding 方案）。
    /// </summary>
    public sealed class RoleItemViewModel : ViewModelBase
    {
        /// <summary>
        /// 行对应的角色实体
        /// </summary>
        public SysRole Role { get; }

        /// <summary>
        /// 是否为系统内置角色（名称匹配系统保留名称，不可删除）
        /// </summary>
        public bool IsSystemRole { get; }

        private bool _isRoleInUse;
        /// <summary>
        /// 角色是否正被用户使用（由父视图模型刷新时查询填充，替代旧转换器绑定评估时查库）
        /// </summary>
        public bool IsRoleInUse
        {
            get => _isRoleInUse;
            set => this.RaiseAndSetIfChanged(ref _isRoleInUse, value);
        }

        private readonly ObservableAsPropertyHelper<bool> _canEditRow;
        /// <summary>
        /// 行编辑按钮可用性（当前用户拥有编辑角色权限）
        /// </summary>
        public bool CanEditRow => _canEditRow.Value;

        private readonly ObservableAsPropertyHelper<bool> _canDeleteRow;
        /// <summary>
        /// 行删除按钮可用性：拥有删除角色权限 && 非系统内置角色 && 角色未被使用
        /// （对齐旧 MultiBinding "RoleExist" 模式语义）
        /// </summary>
        public bool CanDeleteRow => _canDeleteRow.Value;

        /// <summary>
        /// 构造行视图模型
        /// </summary>
        /// <param name="role">角色实体</param>
        /// <param name="permissionService">权限服务</param>
        public RoleItemViewModel(SysRole role, IPermissionService permissionService)
        {
            Role = role;
            IsSystemRole = SysAutoCreatedManager.IsSysAutoCreated(role.RoleName);

            _canEditRow = permissionService.ObservePermission(PermissionType.EditRole)
                .ToProperty(this, x => x.CanEditRow);

            _canDeleteRow = permissionService.ObservePermission(PermissionType.DeleteRole)
                .CombineLatest(this.WhenAnyValue(x => x.IsRoleInUse),
                    (hasPermission, isInUse) => hasPermission && !IsSystemRole && !isInUse)
                .ToProperty(this, x => x.CanDeleteRow);
        }
    }
}
