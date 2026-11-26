using System.Collections.ObjectModel;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Service.SysUserManage;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.SysUser
{
    public class RoleManagementViewModel : ViewModelBase
    {
        private readonly ISysUserService _sysUserService;
        private readonly SysSharedResources? _sysSharedResources;
        private readonly IPermissionService _permissionService;
        private readonly INotificationService _notification;

        public RoleManagementViewModel(IPermissionService permissionService, ISysUserService sysUserService, SysSharedResources? sysSharedResources, INotificationService notification)
        {
            // G7-2：依赖改为构造函数注入，本 VM 不再从宿主全局容器 pull
            _sysUserService = sysUserService;
            _sysSharedResources = sysSharedResources;
            _permissionService = permissionService;
            _notification = notification;

            Roles = new ObservableCollection<RoleItemViewModel>();
            _selectedPermissionList = new ObservableCollection<PermissionInfo>();
            _permissionList = _permissionService.GetAllPermissionInfos();

            // 初始化命令
            var canOperate = this.WhenAnyValue(x => x.SelectedRole).Select(r => r != null);
            var canEdit = this.WhenAnyValue(x => x.EditRole).Select(r => r != null);
            RefreshCommand = ReactiveCommand.CreateFromTask(RefreshAsync);
            AddRoleCommand = ReactiveCommand.Create(AddRole);
            SaveRoleCommand = ReactiveCommand.CreateFromTask(SaveAsync, canEdit);
            DeleteRoleCommand = ReactiveCommand.CreateFromTask(DeleteAsync, canOperate);
            // 新增：编辑与关闭弹窗命令
            EditRoleCommand = ReactiveCommand.Create(OpenEditDialog, canOperate);
            CloseEditDialogCommand = ReactiveCommand.Create(() => { IsEditDialogOpen = false; });
            SaveAndNewCommand = ReactiveCommand.CreateFromTask(SaveAndNewAsync, canEdit);
            // 新增：行级操作命令（行DataContext为RoleItemViewModel）
            EditRoleRowCommand = ReactiveCommand.Create<RoleItemViewModel>(item => { SelectedRoleItem = item; OpenEditDialog(); });
            DeleteRoleRowCommand = ReactiveCommand.CreateFromTask<RoleItemViewModel>(async item => { SelectedRoleItem = item; await DeleteAsync(); });
            // 新增：添加按钮权限（响应式，随登录状态自动更新）
            _canAddRole = _permissionService.ObservePermission(PermissionType.AddNewRole)
                .ToProperty(this, x => x.CanAddRole);
            // 初始化数据
            _ = LoadInitAsync();
            // 弹窗标题（响应式：随新增/编辑模式与语言切换自动更新）
            _dialogTitle = LanguageChanged
                .StartWith(RxVoid.Default)
                .CombineLatest(this.WhenAnyValue(x => x.IsAddNew),
                    (_, isNew) => isNew
                        ? LanguageManager.Instance["RMV_AddDialogTitle"]
                        : LanguageManager.Instance["RMV_EditDialogTitle"])
                .ToProperty(this, x => x.DialogTitle);
        }

        private async Task LoadInitAsync()
        {
            await RefreshAsync();
        }

        private bool ValidateRoleNameUniqueness()
        {
            if (EditRole is null)
            {
                HasRoleNameError = false;
                RoleNameErrorMessage = string.Empty;
                return true;
            }
            string name = EditRole.RoleName ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                HasRoleNameError = true;
                RoleNameErrorMessage = LanguageManager.Instance["RMV_RoleNameEmptyError"];
                return false;
            }
            bool exists = Roles.Any(r => !Equals(r.Role.SysRoleId, EditRole.SysRoleId) && string.Equals(r.Role.RoleName, name, StringComparison.OrdinalIgnoreCase));
            if (exists)
            {
                HasRoleNameError = true;
                RoleNameErrorMessage = LanguageManager.Instance["RMV_RoleNameExistsError"];
                return false;
            }
            HasRoleNameError = false;
            RoleNameErrorMessage = string.Empty;
            return true;
        }

        #region 绑定属性
        private IList<PermissionInfo> _permissionList;
        public IList<PermissionInfo> PermissionList
        {
            get => _permissionList;
            set => this.RaiseAndSetIfChanged(ref _permissionList, value);
        }

        private IList<PermissionInfo> _selectedPermissionList;
        public IList<PermissionInfo> SelectedPermissionList
        {
            get => _selectedPermissionList;
            set => this.RaiseAndSetIfChanged(ref _selectedPermissionList, value);
        }

        private bool _isRoleEditReadOnly;
        public bool IsRoleEditReadOnly
        {
            get => _isRoleEditReadOnly;
            set => this.RaiseAndSetIfChanged(ref _isRoleEditReadOnly, value);
        }

        private bool _isPermissionReadOnly;
        public bool IsPermissionReadOnly
        {
            get => _isPermissionReadOnly;
            set => this.RaiseAndSetIfChanged(ref _isPermissionReadOnly, value);
        }

        private ObservableCollection<RoleItemViewModel> _roles = [];
        public ObservableCollection<RoleItemViewModel> Roles
        {
            get => _roles;
            set => this.RaiseAndSetIfChanged(ref _roles, value);
        }

        private RoleItemViewModel? _selectedRoleItem;
        /// <summary>
        /// 列表选中行（DataGrid 绑定目标，同步刷新 SelectedRole）
        /// </summary>
        public RoleItemViewModel? SelectedRoleItem
        {
            get => _selectedRoleItem;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedRoleItem, value);
                SelectedRole = value?.Role;
            }
        }

        private readonly ObservableAsPropertyHelper<bool> _canAddRole;
        /// <summary>
        /// 添加角色按钮可用性（当前用户拥有添加新角色权限）
        /// </summary>
        public bool CanAddRole => _canAddRole.Value;

        private SysRole? _selectedRole;
        public SysRole? SelectedRole
        {
            get => _selectedRole;
            set
            {
                if (!IsEditDialogOpen)
                {
                    this.RaiseAndSetIfChanged(ref _selectedRole, value);
                    IsRoleEditReadOnly = value != null && SysAutoCreatedManager.IsSysAutoCreated(value.RoleName);
                    IsPermissionReadOnly = value != null && SysAutoCreatedManager.IsSysAutoCreatedAdmin(value.RoleName);
                }

                // 重置角色名错误提示
                HasRoleNameError = false;
                RoleNameErrorMessage = string.Empty;
            }
        }

        // 新增：专门用于弹窗编辑的角色对象
        private SysRole? _editRole;
        public SysRole? EditRole
        {
            get => _editRole;
            set => this.RaiseAndSetIfChanged(ref _editRole, value);
        }

        private bool _isAddNew;
        public bool IsAddNew
        {
            get => _isAddNew;
            set => this.RaiseAndSetIfChanged(ref _isAddNew, value);
        }

        private bool _isEditDialogOpen;
        public bool IsEditDialogOpen
        {
            get => _isEditDialogOpen;
            set => this.RaiseAndSetIfChanged(ref _isEditDialogOpen, value);
        }

        private readonly ObservableAsPropertyHelper<string> _dialogTitle;
        /// <summary>
        /// 弹窗标题（响应式派生：随新增/编辑模式与语言切换自动更新）
        /// </summary>
        public string DialogTitle => _dialogTitle.Value;

        private bool _hasRoleNameError;
        public bool HasRoleNameError
        {
            get => _hasRoleNameError;
            set => this.RaiseAndSetIfChanged(ref _hasRoleNameError, value);
        }

        private string _roleNameErrorMessage = string.Empty;
        public string RoleNameErrorMessage
        {
            get => _roleNameErrorMessage;
            set => this.RaiseAndSetIfChanged(ref _roleNameErrorMessage, value);
        }
        #endregion

        #region 命令
        public ReactiveCommand<RxVoid, RxVoid> RefreshCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AddRoleCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> SaveRoleCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> DeleteRoleCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> EditRoleCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> CloseEditDialogCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> SaveAndNewCommand { get; }
        public ReactiveCommand<RoleItemViewModel, RxVoid> EditRoleRowCommand { get; }
        public ReactiveCommand<RoleItemViewModel, RxVoid> DeleteRoleRowCommand { get; }
        #endregion

        #region 方法
        private void ClearError()
        {
            HasRoleNameError = false;
            RoleNameErrorMessage = string.Empty;
        }

        private async Task RefreshAsync()
        {
            var result = _sysUserService.QuerySysRoles();
            if (result.IsSuccess && result.Data is not null)
            {
                Roles.Clear();
                foreach (var role in result.Data)
                {
                    var item = new RoleItemViewModel(role, _permissionService);
                    // 查询角色是否被使用（替代旧转换器绑定评估时查库；失败默认未被使用）
                    var usingResult = await Task.Run(() => _sysUserService.IsSysRoleUsing(role.RoleName));
                    item.IsRoleInUse = usingResult.IsSuccess && usingResult.Data;
                    Roles.Add(item);
                }
            }
        }

        private void AddRole()
        {
            // 新增角色时，创建一个新的EditRole对象而不是修改SelectedRole
            EditRole = new SysRole
            {
                SysRoleId = Guid.Empty,
                RoleName = string.Empty,
                RoleDescription = string.Empty,
                CreateTime = DateTime.Now,
                UpdateTime = DateTime.Now,
                RolePermissions = []
            };
            SelectedPermissionList = EditRole?.RolePermissions.Select(x => new PermissionInfo(x)).ToList() ?? [];
            IsAddNew = true;
            IsEditDialogOpen = true;
            IsRoleEditReadOnly = false;
            IsPermissionReadOnly = false;
            ClearError();
        }

        private void OpenEditDialog()
        {
            if (SelectedRole is null)
                return;
            // 创建角色副本到EditRole属性，避免直接修改SelectedRole
            EditRole = new SysRole
            {
                SysRoleId = SelectedRole.SysRoleId,
                RoleName = SelectedRole.RoleName,
                RoleDescription = SelectedRole.RoleDescription,
                CreateTime = SelectedRole.CreateTime,
                UpdateTime = SelectedRole.UpdateTime,
                RolePermissions = SelectedRole.RolePermissions?.ToList() ?? []
            };
            // 过滤库中历史废弃权限的残留值（未定义枚举值），避免编辑对话框出现空白权限项
            SelectedPermissionList = EditRole?.RolePermissions?.Where(Enum.IsDefined).Select(x => new PermissionInfo(x)).ToList() ?? [];
            IsAddNew = false;
            IsEditDialogOpen = true;
            ClearError();
        }

        private async Task SaveAsync()
        {
            try
            {
                if (EditRole is null)
                    return;

                if (!ValidateRoleNameUniqueness())
                {
                    return;
                }

                EditRole.UpdateTime = DateTime.Now;
                EditRole.RolePermissions = SelectedPermissionList?.Select(x => x.Value).ToList() ?? [];
                if (EditRole.SysRoleId == Guid.Empty)
                {
                    // 新增
                    var insertResult = _sysUserService.InsertSysRoles([EditRole]);
                    if (insertResult.IsSuccess)
                    {
                        _notification.Success(string.Format(LanguageManager.Instance["RMV_AddRoleSuccessFormat"], EditRole.RoleName));
                        AppLogger.Info(string.Format(LanguageManager.Instance["RMV_AddRoleSuccessFormat"], EditRole.RoleName), category: LogCategory.Security);
                        await RefreshAsync();
                    }
                    else
                    {
                        AppLogger.Error(string.Format(LanguageManager.Instance["RMV_AddRoleErrorFormat"], EditRole.RoleName, insertResult.Message), insertResult.Exception, category: LogCategory.Security);
                        _notification.Error(string.Format(LanguageManager.Instance["RMV_AddRoleErrorFormat"], EditRole.RoleName, insertResult.Message));
                    }
                }
                else
                {
                    // 更新
                    var updateResult = _sysUserService.UpdateSysRoles([EditRole]);
                    if (updateResult.IsSuccess)
                    {
                        if (EditRole.SysRoleId == _sysSharedResources?.NowLoginUser?.SysRole.SysRoleId)
                        {
                            // 当前用户所属角色权限变更，触发全部权限流重算
                            _permissionService.Refresh();
                        }
                        _notification.Success(string.Format(LanguageManager.Instance["RMV_UpdateRoleSuccessFormat"], EditRole.RoleName));
                        AppLogger.Info(string.Format(LanguageManager.Instance["RMV_UpdateRoleSuccessFormat"], EditRole.RoleName), category: LogCategory.Security);
                        await RefreshAsync();
                    }
                    else
                    {
                        AppLogger.Error(string.Format(LanguageManager.Instance["RMV_UpdateRoleErrorFormat"], EditRole.RoleName, updateResult.Message), updateResult.Exception, category: LogCategory.Security);
                        _notification.Error(string.Format(LanguageManager.Instance["RMV_UpdateRoleErrorFormat"], EditRole.RoleName, updateResult.Message));
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error(string.Format(LanguageManager.Instance["RMV_SaveRoleErrorFormat"], ex.Message), ex, category: LogCategory.Security);
                _notification.Error(string.Format(LanguageManager.Instance["RMV_SaveRoleErrorFormat"], ex.Message));
            }
            finally
            {
                IsEditDialogOpen = false;
                EditRole = null; // 清空编辑对象
            }
        }

        private async Task SaveAndNewAsync()
        {
            try
            {
                if (EditRole is null)
                    return;

                if (!ValidateRoleNameUniqueness())
                {
                    return;
                }

                EditRole.UpdateTime = DateTime.Now;
                EditRole.RolePermissions = SelectedPermissionList?.Select(x => x.Value).ToList() ?? [];

                if (EditRole.SysRoleId == Guid.Empty)
                {
                    // 新增
                    var insertResult = _sysUserService.InsertSysRoles([EditRole]);
                    if (insertResult.IsSuccess)
                    {
                        _notification.Success(string.Format(LanguageManager.Instance["RMV_AddRoleSuccessFormat"], EditRole.RoleName));
                        AppLogger.Info(string.Format(LanguageManager.Instance["RMV_AddRoleSuccessFormat"], EditRole.RoleName), category: LogCategory.Security);
                        await RefreshAsync();
                        // 保存成功后创建新的编辑对象
                        AddRole();
                    }
                    else
                    {
                        AppLogger.Error(string.Format(LanguageManager.Instance["RMV_AddRoleErrorFormat"], EditRole.RoleName, insertResult.Message), insertResult.Exception, category: LogCategory.Security);
                        _notification.Error(string.Format(LanguageManager.Instance["RMV_AddRoleErrorFormat"], EditRole.RoleName, insertResult.Message));
                        IsEditDialogOpen = false;
                        EditRole = null;
                    }
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error(string.Format(LanguageManager.Instance["RMV_SaveRoleErrorFormat"], ex.Message), ex, category: LogCategory.Security);
                _notification.Error(string.Format(LanguageManager.Instance["RMV_SaveRoleErrorFormat"], ex.Message));
                IsEditDialogOpen = false;
                EditRole = null;
            }
            finally
            {
                IsEditDialogOpen = false;
            }
        }

        private async Task DeleteAsync()
        {
            if (SelectedRole is null)
                return;

            var messageBoxResult = AppFramework.UI.Controls.AntMessageBox.Show(LanguageManager.Instance["RMV_DeleteConfirmMessage"],
                LanguageManager.Instance["RMV_DeleteConfirmTitle"],
                System.Windows.MessageBoxButton.OKCancel,
                System.Windows.MessageBoxImage.Warning);

            if (messageBoxResult == System.Windows.MessageBoxResult.OK)
            {
                var deleteResult = _sysUserService.DeleteSysRoles([SelectedRole]);

                if (deleteResult.IsSuccess)
                {
                    _notification.Success(string.Format(LanguageManager.Instance["RMV_DeleteRoleSuccessFormat"], SelectedRole.RoleName));
                    AppLogger.Info(string.Format(LanguageManager.Instance["RMV_DeleteRoleSuccessFormat"], SelectedRole.RoleName), category: LogCategory.Security);
                    SelectedRole = null;
                    await RefreshAsync();
                }
                else
                {
                    AppLogger.Error(string.Format(LanguageManager.Instance["RMV_DeleteRoleErrorFormat"], SelectedRole.RoleName, deleteResult.Message), deleteResult.Exception, category: LogCategory.Security);
                }
            }
        }
        #endregion
    }
}
