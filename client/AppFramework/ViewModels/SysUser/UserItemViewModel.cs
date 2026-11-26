using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.SysUser
{
    /// <summary>
    /// 用户列表行视图模型：包装 <see cref="SysUserDto"/> 并提供行内操作按钮的响应式权限属性
    /// （替代旧的 XAML 权限转换器 + MultiBinding 方案）。
    /// </summary>
    public sealed class UserItemViewModel : ViewModelBase
    {
        /// <summary>
        /// 行对应的用户实体
        /// </summary>
        public SysUserDto User { get; }

        /// <summary>
        /// 是否为系统保留用户（名称匹配系统保留名称，不可删除/重置密码按场景保护）
        /// </summary>
        public bool IsSystemUser { get; }

        /// <summary>
        /// 是否为重置密码保护用户（系统管理员/操作员/登录设置中的默认用户）
        /// </summary>
        public bool IsResetPasswordProtected { get; }

        private readonly ObservableAsPropertyHelper<bool> _canEditRow;
        /// <summary>
        /// 行编辑按钮可用性（当前用户拥有编辑用户权限）
        /// </summary>
        public bool CanEditRow => _canEditRow.Value;

        private readonly ObservableAsPropertyHelper<bool> _canResetPasswordRow;
        /// <summary>
        /// 行重置密码按钮可用性：拥有重置密码权限 && 非保护用户
        /// （对齐旧 MultiBinding "ResetPassword" 模式语义）
        /// </summary>
        public bool CanResetPasswordRow => _canResetPasswordRow.Value;

        private readonly ObservableAsPropertyHelper<bool> _canDeleteRow;
        /// <summary>
        /// 行删除按钮可用性：拥有删除用户权限 && 非系统保留用户 && 非当前登录用户
        /// （对齐旧 MultiBinding "NotEqual" 模式语义）
        /// </summary>
        public bool CanDeleteRow => _canDeleteRow.Value;

        /// <summary>
        /// 构造行视图模型
        /// </summary>
        /// <param name="user">用户实体</param>
        /// <param name="permissionService">权限服务</param>
        /// <param name="defaultUserName">登录设置中的默认用户名（该用户不允许重置密码）</param>
        public UserItemViewModel(SysUserDto user, IPermissionService permissionService, string defaultUserName)
        {
            User = user;
            IsSystemUser = SysAutoCreatedManager.IsSysAutoCreated(user.UserName);
            IsResetPasswordProtected = SysAutoCreatedManager.IsSysAutoCreatedAdmin(user.UserName)
                || SysAutoCreatedManager.IsSysAutoCreatedOperator(user.UserName)
                || string.Equals(user.UserName, defaultUserName, StringComparison.Ordinal);

            _canEditRow = permissionService.ObservePermission(PermissionType.EditUser)
                .ToProperty(this, x => x.CanEditRow);

            _canResetPasswordRow = permissionService.ObservePermission(PermissionType.ResetPassword)
                .Select(hasPermission => hasPermission && !IsResetPasswordProtected)
                .ToProperty(this, x => x.CanResetPasswordRow);

            _canDeleteRow = permissionService.ObservePermission(PermissionType.DeleteUser)
                .CombineLatest(permissionService.ObserveCurrentUser(),
                    (hasPermission, currentUser) => hasPermission
                        && !IsSystemUser
                        && (currentUser is null || currentUser.SysUserId != user.SysUserId))
                .ToProperty(this, x => x.CanDeleteRow);
        }
    }
}
