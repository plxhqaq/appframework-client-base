using AppFramework.Core.Share.ViewModels;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;
using ReactiveUI.Primitives;
using ReactiveUI.Primitives.Signals;

namespace AppFramework.Core.Share.Model
{
    /// <summary>
    /// 响应式权限服务：基于当前登录用户的角色权限提供查询与可观察流。
    /// 权限状态随登录/注销/切换用户自动推送，替代旧的 XAML 权限转换器方案。
    /// </summary>
    public interface IPermissionService
    {
        /// <summary>
        /// 当前登录用户（未登录为 null）
        /// </summary>
        SysUserDto? CurrentUser { get; }

        /// <summary>
        /// 是否已登录
        /// </summary>
        bool IsLoggedIn { get; }

        /// <summary>
        /// 判断当前用户是否拥有指定权限
        /// </summary>
        bool HasPermission(PermissionType permission);

        /// <summary>
        /// 判断当前用户是否同时拥有全部指定权限
        /// </summary>
        bool HasAllPermissions(params PermissionType[] permissions);

        /// <summary>
        /// 当前用户变化流（含初始值；在 UI 线程通知）
        /// </summary>
        IObservable<SysUserDto?> ObserveCurrentUser();

        /// <summary>
        /// 指定权限全部满足时为 true 的流（未登录为 false，含初始值）
        /// </summary>
        IObservable<bool> ObservePermission(params PermissionType[] permissions);

        /// <summary>
        /// 获取全部权限项（供角色编辑 UI 列表）
        /// </summary>
        IList<PermissionInfo> GetAllPermissionInfos();

        /// <summary>
        /// 显式触发权限重算（当前用户所属角色的权限被修改后调用）
        /// </summary>
        void Refresh();
    }

    /// <inheritdoc/>
    public sealed class PermissionService : IPermissionService
    {
        private readonly SysSharedResources _sysSharedResources;
        private readonly Signal<SysUserDto?> _userChanged = new();

        /// <inheritdoc/>
        public SysUserDto? CurrentUser => _sysSharedResources.NowLoginUser;

        /// <inheritdoc/>
        public bool IsLoggedIn => CurrentUser is not null;

        /// <summary>
        /// 构造权限服务
        /// </summary>
        /// <param name="sysSharedResources">共享资源（当前登录用户持有者）</param>
        public PermissionService(SysSharedResources sysSharedResources)
        {
            _sysSharedResources = sysSharedResources;
            _sysSharedResources.LoginUserChanged += OnLoginUserChanged;
        }

        private void OnLoginUserChanged(SysUserDto? sysUserDto, LoginChangedType changedType)
        {
            PublishUser(sysUserDto);
        }

        /// <summary>
        /// 在 UI 线程发出用户变化信号（旧方案由 WPF 绑定引擎隐式跨线程调度，此处显式统一）
        /// </summary>
        private void PublishUser(SysUserDto? user)
        {
            ViewModelBase.ExecuteOnUIThread(() => _userChanged.OnNext(user));
        }

        /// <inheritdoc/>
        public bool HasPermission(PermissionType permission)
        {
            var user = CurrentUser;
            return user is not null && user.SysRole.RolePermissions.Contains(permission);
        }

        /// <inheritdoc/>
        public bool HasAllPermissions(params PermissionType[] permissions)
        {
            var user = CurrentUser;
            return user is not null && permissions.All(p => user.SysRole.RolePermissions.Contains(p));
        }

        /// <inheritdoc/>
        public IObservable<SysUserDto?> ObserveCurrentUser()
        {
            return _userChanged
                .StartWith(CurrentUser);
        }

        /// <inheritdoc/>
        public IObservable<bool> ObservePermission(params PermissionType[] permissions)
        {
            ArgumentNullException.ThrowIfNull(permissions);
            return ObserveCurrentUser()
                .Select(user => user is not null && permissions.All(p => user.SysRole.RolePermissions.Contains(p)))
                .DistinctUntilChanged();
        }

        /// <inheritdoc/>
        public IList<PermissionInfo> GetAllPermissionInfos()
        {
            return Enum.GetValues<PermissionType>()
                .Select(x => new PermissionInfo(x))
                .ToList();
        }

        /// <inheritdoc/>
        public void Refresh()
        {
            PublishUser(CurrentUser);
        }
    }
}
