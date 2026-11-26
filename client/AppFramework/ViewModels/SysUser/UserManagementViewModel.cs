using System.Collections.ObjectModel;
using AppFramework.Core.Hash;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Service.SysUserManage;
using AppFramework.Entity.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.SysUser
{
    public class UserManagementViewModel : ViewModelBase
    {
        private readonly ISysUserService _sysUserService;
        private readonly SysSharedResources? _sysSharedResources;
        private readonly IPermissionService _permissionService;
        private readonly INotificationService _notification;

        private string? _password = null;
        private bool _isCheckedSpaceUserName = true;
        private bool _isCheckedSpacePassword = true;

        public UserManagementViewModel(IPermissionService permissionService, ISysUserService sysUserService, SysSharedResources? sysSharedResources, INotificationService notification)
        {
            // G7-2：依赖改为构造函数注入，本 VM 不再从宿主全局容器 pull
            _sysUserService = sysUserService;
            _sysSharedResources = sysSharedResources;
            _permissionService = permissionService;
            _notification = notification;

            Users = [];
            Roles = [];

            // 初始化命令
            var canOperate = this.WhenAnyValue(x => x.SelectedUser).Select(u => u != null);
            var canSave = this.WhenAnyValue(x => x.EditUser).Select(u => u != null);
            RefreshCommand = ReactiveCommand.CreateFromTask(RefreshAsync);
            AddUserCommand = ReactiveCommand.Create(AddUser);
            SaveUserCommand = ReactiveCommand.CreateFromTask(SaveAsync, canSave);
            DeleteUserCommand = ReactiveCommand.CreateFromTask(DeleteAsync, canOperate);
            // 新增：编辑与关闭弹窗命令
            EditUserCommand = ReactiveCommand.Create(OpenEditDialog, canOperate);
            CloseEditDialogCommand = ReactiveCommand.Create(() => { IsEditDialogOpen = false; });
            CloseResetPasswordDialogCommand = ReactiveCommand.Create(() => { IsResetPasswordDialogOpen = false; });
            // 新增：行级操作命令（行DataContext为UserItemViewModel）
            EditUserRowCommand = ReactiveCommand.Create<UserItemViewModel>(item => { SelectedUserItem = item; OpenEditDialog(); });
            DeleteUserRowCommand = ReactiveCommand.CreateFromTask<UserItemViewModel>(async item => { SelectedUserItem = item; await DeleteAsync(); });
            ResetUserPasswordCommand = ReactiveCommand.Create<UserItemViewModel>(item => { SelectedUserItem = item; OpenResetPasswordDialog(); });
            // 新增：添加按钮权限（响应式，随登录状态自动更新）
            _canAddUser = _permissionService.ObservePermission(PermissionType.AddNewUser)
                .ToProperty(this, x => x.CanAddUser);
            // 初始化数据
            _ = LoadInitAsync();
            // 弹窗标题（响应式：随新增/编辑模式与语言切换自动更新）
            _dialogTitle = LanguageChanged
                .StartWith(RxVoid.Default)
                .CombineLatest(this.WhenAnyValue(x => x.IsAddNew),
                    (_, isNew) => isNew
                        ? LanguageManager.Instance["UMV_AddDialogTitle"]
                        : LanguageManager.Instance["UMV_EditDialogTitle"])
                .ToProperty(this, x => x.DialogTitle);
        }

        private async Task LoadInitAsync()
        {
            await LoadRolesAsync();
            await RefreshAsync();
        }

        /// <summary>
        /// 页面每次进入时重载：本页 View/VM 为常驻单例（切换 Tab 时宿主只是重新取回同一实例，
        /// 构造期的 LoadInitAsync 只执行一次），而在角色管理页新增/删除角色后需让角色下拉与用户列表
        /// 与数据库保持一致。由 UserManagementView 的 IsVisibleChanged 在每次切到本 Tab 时调用。
        /// </summary>
        public Task ReloadOnShowAsync() => LoadInitAsync();

        private bool ValidateUserNameUniqueness()
        {
            if (EditUser is null)
            {
                HasUserNameError = false;
                UserNameErrorMessage = string.Empty;
                return true;
            }
            string name = EditUser.UserName ?? string.Empty;
            if (_sysSharedResources is not null && !_sysSharedResources.NowSysLoginSetting.IsAllowEmptyUserName && _isCheckedSpaceUserName)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    HasUserNameError = true;
                    UserNameErrorMessage = LanguageManager.Instance["UMV_UserNameEmptyError"];
                    return false;
                }
            }
            bool exists = Users.Any(u => !Equals(u.User.SysUserId, EditUser.SysUserId) && string.Equals(u.User.UserName, name, StringComparison.OrdinalIgnoreCase));
            if (exists)
            {
                HasUserNameError = true;
                UserNameErrorMessage = LanguageManager.Instance["UMV_UserNameExistsError"];
                return false;
            }
            HasUserNameError = false;
            UserNameErrorMessage = string.Empty;
            return true;
        }

        public void SaveUser(string password, string passwordComfirm)
        {
            ClearError();
            if (!ValidateUserNameUniqueness())
            {
                return;
            }
            if (_sysSharedResources is not null && !_sysSharedResources.NowSysLoginSetting.IsAllowEmptyPassword && _isCheckedSpacePassword)
            {
                if (string.IsNullOrWhiteSpace(password))
                {
                    HasPasswordError = true;
                    PasswordErrorMessage = LanguageManager.Instance["UMV_PasswordEmptyError"];
                    return;
                }
            }
            if (!passwordComfirm.Equals(password))
            {
                HasPasswordComfirmError = true;
                PasswordComfirmErrorMessage = LanguageManager.Instance["UMV_PasswordConfirmNotMatchError"];
                return;
            }
            _password = password;
            SaveUserCommand?.Execute().Subscribe();
        }

        /// <summary>
        /// 重置密码。阶段 4 D4b：由 <c>async void</c> 收为 <see cref="Task"/>，
        /// 由调用方（视图的按钮事件）await。旧写法是 <c>async void</c>：中途抛出的异常（如刷新失败、Argon2 异常）
        /// 会回落到 UI 同步上下文当作未处理异常分发，直接拖垮进程，也无法在测试里等待完成。
        /// </summary>
        public async Task ResetPasswordAsync(string oldPassword, string password, string passwordComfirm)
        {
            if (SelectedUser == null)
                return;
            ClearError();
            var result = _sysUserService.VerifySysUser(SelectedUser.UserName, oldPassword, out _);
            if (!result.IsSuccess)
            {
                _notification.Error(string.Format(LanguageManager.Instance["UMV_ResetPasswordErrorFormat"], result.Message));
                AppLogger.Error(string.Format(LanguageManager.Instance["UMV_ResetPasswordErrorFormat"], result.Message), result.Exception, category: LogCategory.Security);
                return;
            }
            if (!result.Data)
            {
                HasResetPasswordOldError = true;
                ResetPasswordErrorMessage = LanguageManager.Instance["UMV_ResetPasswordOldPasswordWrongError"];
                // 尝试使用系统创建的管理员的密码进行重置
                result = _sysUserService.VerifySysUser(SysAutoCreatedManager.AdminUserName, oldPassword, out _);
                if (!result.IsSuccess)
                {
                    _notification.Error(string.Format(LanguageManager.Instance["UMV_ResetPasswordErrorFormat"], result.Message));
                    AppLogger.Error(string.Format(LanguageManager.Instance["UMV_ResetPasswordErrorFormat"], result.Message), result.Exception, category: LogCategory.Security);
                    return;
                }
                if (!result.Data)
                {
                    HasResetPasswordOldError = true;
                    ResetPasswordErrorMessage = LanguageManager.Instance["UMV_ResetPasswordOldPasswordWrongError"];
                    return;
                }
            }
            if (_sysSharedResources is not null && !_sysSharedResources.NowSysLoginSetting.IsAllowEmptyPassword && _isCheckedSpacePassword)
            {
                if (string.IsNullOrWhiteSpace(password))
                {
                    HasResetPasswordError = true;
                    ResetPasswordErrorMessage = LanguageManager.Instance["UMV_ResetPasswordNewPasswordEmptyError"];
                    return;
                }
            }
            result = _sysUserService.VerifySysUser(SelectedUser.UserName, password, out _);
            if (!result.IsSuccess)
            {
                _notification.Error(string.Format(LanguageManager.Instance["UMV_ResetPasswordErrorFormat"], result.Message));
                AppLogger.Error(string.Format(LanguageManager.Instance["UMV_ResetPasswordErrorFormat"], result.Message), result.Exception, category: LogCategory.Security);
                return;
            }
            if (result.Data)
            {
                HasResetPasswordError = true;
                ResetPasswordErrorMessage = LanguageManager.Instance["UMV_ResetPasswordSameAsOldError"];
                return;
            }
            if (!passwordComfirm.Equals(password))
            {
                HasResetPasswordComfirmError = true;
                ResetPasswordErrorMessage = LanguageManager.Instance["UMV_PasswordConfirmNotMatchError"];
                return;
            }
            // 重置密码
            var salt = Argon2Helper.GenerateSalt();
            SelectedUser.PasswordSalt = salt;
            SelectedUser.Password = Argon2Helper.HashPassword(password, salt);
            var result_save = _sysUserService.UpdateSysUsers([SelectedUser]);
            if (result_save.IsSuccess)
            {
                if (SelectedUser.SysUserId == _sysSharedResources?.NowLoginUser?.SysUserId)
                {
                    // 当前登录用户注销
                    _sysSharedResources.NowLoginUser = null;
                }
                IsResetPasswordDialogOpen = false;
                _notification.Success(LanguageManager.Instance["UMV_ResetPasswordSuccess"]);
                AppLogger.Info(string.Format(LanguageManager.Instance["UMV_ResetPasswordLogInfoFormat"], SelectedUser.ShowUserName), category: LogCategory.Security);
                await RefreshAsync();
            }
            else
            {
                _notification.Error(string.Format(LanguageManager.Instance["UMV_ResetPasswordErrorFormat"], result_save.Message));
                AppLogger.Error(string.Format(LanguageManager.Instance["UMV_ResetPasswordErrorFormat"], result_save.Message), result_save.Exception, category: LogCategory.Security);
            }
        }

        #region 绑定属性
        private ObservableCollection<UserItemViewModel> _users = new();
        public ObservableCollection<UserItemViewModel> Users
        {
            get => _users;
            set => this.RaiseAndSetIfChanged(ref _users, value);
        }

        private UserItemViewModel? _selectedUserItem;
        /// <summary>
        /// 列表选中行（DataGrid 绑定目标，同步刷新 SelectedUser）
        /// </summary>
        public UserItemViewModel? SelectedUserItem
        {
            get => _selectedUserItem;
            set
            {
                this.RaiseAndSetIfChanged(ref _selectedUserItem, value);
                SelectedUser = value?.User;
            }
        }

        private readonly ObservableAsPropertyHelper<bool> _canAddUser;
        /// <summary>
        /// 添加用户按钮可用性（当前用户拥有添加新用户权限）
        /// </summary>
        public bool CanAddUser => _canAddUser.Value;

        private SysUserDto? _selectedUser;
        public SysUserDto? SelectedUser
        {
            get => _selectedUser;
            set
            {
                // 更新是否允许编辑用户名
                if (!IsEditDialogOpen && !IsResetPasswordDialogOpen)
                {
                    this.RaiseAndSetIfChanged(ref _selectedUser, value);
                    var nowUserId = _sysSharedResources?.NowLoginUser?.SysUserId;
                    IsUserNameReadOnly = value != null && ((nowUserId.HasValue && value.SysUserId == nowUserId.Value) || SysAutoCreatedManager.IsSysAutoCreated(value.UserName));
                    IsUserRoleReadOnly = value != null && SysAutoCreatedManager.IsSysAutoCreatedAdmin(value.UserName);
                    IsNotUserEnableReadOnly = !(value != null && ((nowUserId.HasValue && value.SysUserId == nowUserId.Value) || SysAutoCreatedManager.IsSysAutoCreatedAdmin(value.UserName) || SysAutoCreatedManager.IsSysAutoCreatedOperator(value.UserName)));
                    // 重置用户名错误提示
                    HasUserNameError = false;
                    UserNameErrorMessage = string.Empty;
                }
            }
        }

        private SysUserDto? _editUser;
        public SysUserDto? EditUser
        {
            get => _editUser;
            set => this.RaiseAndSetIfChanged(ref _editUser, value);
        }

        private ObservableCollection<SysRole> _roles = new();
        public ObservableCollection<SysRole> Roles
        {
            get => _roles;
            set => this.RaiseAndSetIfChanged(ref _roles, value);
        }
        private bool _isAddNew;
        public bool IsAddNew
        {
            get => _isAddNew;
            set => this.RaiseAndSetIfChanged(ref _isAddNew, value);
        }
        // 新增：弹窗开关
        private bool _isEditDialogOpen;
        public bool IsEditDialogOpen
        {
            get => _isEditDialogOpen;
            set
            {
                this.RaiseAndSetIfChanged(ref _isEditDialogOpen, value);
                IsShowMore = false;
            }
        }
        // 新增：弹窗标题与保存按钮文本
        private readonly ObservableAsPropertyHelper<string> _dialogTitle;
        /// <summary>
        /// 弹窗标题（响应式派生：随新增/编辑模式与语言切换自动更新）
        /// </summary>
        public string DialogTitle => _dialogTitle.Value;

        // 新增：用户名编辑控制与错误提示
        private bool _isUserEnableReadOnly;
        public bool IsNotUserEnableReadOnly
        {
            get => _isUserEnableReadOnly;
            set => this.RaiseAndSetIfChanged(ref _isUserEnableReadOnly, value);
        }
        private bool _isUserNameReadOnly;
        public bool IsUserNameReadOnly
        {
            get => _isUserNameReadOnly;
            set => this.RaiseAndSetIfChanged(ref _isUserNameReadOnly, value);
        }
        private bool _isUserRoleReadOnly;
        public bool IsUserRoleReadOnly
        {
            get => _isUserRoleReadOnly;
            set => this.RaiseAndSetIfChanged(ref _isUserRoleReadOnly, value);
        }
        private bool _hasUserNameError;
        public bool HasUserNameError
        {
            get => _hasUserNameError;
            set => this.RaiseAndSetIfChanged(ref _hasUserNameError, value);
        }
        private string _userNameErrorMessage = string.Empty;
        public string UserNameErrorMessage
        {
            get => _userNameErrorMessage;
            set => this.RaiseAndSetIfChanged(ref _userNameErrorMessage, value);
        }

        private bool _hasPasswordError;
        public bool HasPasswordError
        {
            get => _hasPasswordError;
            set => this.RaiseAndSetIfChanged(ref _hasPasswordError, value);
        }
        private string _passwordErrorMessage = string.Empty;
        public string PasswordErrorMessage
        {
            get => _passwordErrorMessage;
            set => this.RaiseAndSetIfChanged(ref _passwordErrorMessage, value);
        }
        private bool _hasPasswordComfirmError;
        public bool HasPasswordComfirmError
        {
            get => _hasPasswordComfirmError;
            set => this.RaiseAndSetIfChanged(ref _hasPasswordComfirmError, value);
        }
        private string _passwordComfirmErrorMessage = string.Empty;
        public string PasswordComfirmErrorMessage
        {
            get => _passwordComfirmErrorMessage;
            set => this.RaiseAndSetIfChanged(ref _passwordComfirmErrorMessage, value);
        }
        private bool _isShowMore;
        public bool IsShowMore
        {
            get => _isShowMore;
            set => this.RaiseAndSetIfChanged(ref _isShowMore, value);
        }

        private bool _isResetPasswordDialogOpen;
        public bool IsResetPasswordDialogOpen
        {
            get => _isResetPasswordDialogOpen;
            set => this.RaiseAndSetIfChanged(ref _isResetPasswordDialogOpen, value);
        }

        private bool _hasResetPasswordError;
        public bool HasResetPasswordError
        {
            get => _hasResetPasswordError;
            set => this.RaiseAndSetIfChanged(ref _hasResetPasswordError, value);
        }
        private bool _hasResetPasswordComfirmError;
        public bool HasResetPasswordComfirmError
        {
            get => _hasResetPasswordComfirmError;
            set => this.RaiseAndSetIfChanged(ref _hasResetPasswordComfirmError, value);
        }
        private bool _hasResetPasswordOldError;
        public bool HasResetPasswordOldError
        {
            get => _hasResetPasswordOldError;
            set => this.RaiseAndSetIfChanged(ref _hasResetPasswordOldError, value);
        }
        private string _resetPasswordErrorMessage = string.Empty;
        public string ResetPasswordErrorMessage
        {
            get => _resetPasswordErrorMessage;
            set => this.RaiseAndSetIfChanged(ref _resetPasswordErrorMessage, value);
        }
        #endregion

        #region 命令
        public ReactiveCommand<RxVoid, RxVoid> RefreshCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AddUserCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> SaveUserCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> DeleteUserCommand { get; }
        // 新增：编辑与关闭弹窗命令
        public ReactiveCommand<RxVoid, RxVoid> EditUserCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> CloseEditDialogCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> CloseResetPasswordDialogCommand { get; }
        // 新增：行级操作命令
        public ReactiveCommand<UserItemViewModel, RxVoid> EditUserRowCommand { get; }
        public ReactiveCommand<UserItemViewModel, RxVoid> DeleteUserRowCommand { get; }
        public ReactiveCommand<UserItemViewModel, RxVoid> ResetUserPasswordCommand { get; }
        #endregion

        #region 方法
        private void ClearError()
        {
            HasUserNameError = false;
            UserNameErrorMessage = string.Empty;
            HasPasswordError = false;
            PasswordErrorMessage = string.Empty;
            HasPasswordComfirmError = false;
            PasswordComfirmErrorMessage = string.Empty;
            HasResetPasswordError = false;
            HasResetPasswordOldError = false;
            HasResetPasswordComfirmError = false;
            ResetPasswordErrorMessage = string.Empty;
        }

        private Task LoadRolesAsync()
        {
            var rolesResult = _sysUserService.QuerySysRoles();
            if (rolesResult.IsSuccess && rolesResult.Data is not null)
            {
                Roles.Clear();
                foreach (var role in rolesResult.Data)
                {
                    Roles.Add(role);
                }
            }
            return Task.CompletedTask;
        }

        private Task RefreshAsync()
        {
            var result = _sysUserService.QuerySysUsers();
            if (result.IsSuccess && result.Data is not null)
            {
                Users.Clear();
                var defaultUserName = _sysSharedResources?.NowSysLoginSetting.DefaultUser?.UserName ?? string.Empty;
                foreach (var user in result.Data)
                {
                    Users.Add(new UserItemViewModel(user, _permissionService, defaultUserName));
                }
            }
            return Task.CompletedTask;
        }

        private void AddUser()
        {
            SelectedUser = null;
            EditUser = new SysUserDto
            {
                SysUserId = Guid.Empty,
                UserName = string.Empty,
                SysRole = Roles.FirstOrDefault() ?? new SysRole(),
                TelephoneNumber = string.Empty,
                Email = string.Empty,
                Description = string.Empty,
                Remark = string.Empty,
                IsEnable = true,
            };
            // 新建用户允许编辑用户名
            IsUserNameReadOnly = false;
            IsNotUserEnableReadOnly = true;
            IsAddNew = true;
            _isCheckedSpaceUserName = true;
            _isCheckedSpacePassword = true;
            // 打开弹窗
            IsEditDialogOpen = true;
            // 清空错误
            ClearError();
        }

        private void OpenEditDialog()
        {
            if (SelectedUser is null)
                return;
            // 创建SelectedUser的副本用于编辑，避免直接修改原对象
            EditUser = new SysUserDto
            {
                SysUserId = SelectedUser.SysUserId,
                UserName = SelectedUser.UserName,
                Password = SelectedUser.Password,
                PasswordSalt = SelectedUser.PasswordSalt,
                SysRole = SelectedUser.SysRole,
                TelephoneNumber = SelectedUser.TelephoneNumber,
                Email = SelectedUser.Email,
                Description = SelectedUser.Description,
                Remark = SelectedUser.Remark,
                IsEnable = SelectedUser.IsEnable,
                CreateTime = SelectedUser.CreateTime,
                UpdateTime = SelectedUser.UpdateTime,
                LastLoginTime = SelectedUser.LastLoginTime,
                Avatar = SelectedUser.Avatar,
                Gavatar = SelectedUser.Gavatar,
                LoginTimes = SelectedUser.LoginTimes,
                ShowRoleName = SelectedUser.ShowRoleName,
                ShowUserName = SelectedUser.ShowUserName,
            };
            if (string.IsNullOrEmpty(SelectedUser.UserName))
            {
                EditUser.UserName = string.Empty;
            }
            IsAddNew = false;
            _isCheckedSpaceUserName = !EditUser.UserName.Equals(string.Empty);
            _isCheckedSpacePassword = !EditUser.Password.SequenceEqual([]);
            IsEditDialogOpen = true;
            // 初始化错误状态
            ClearError();
        }

        private async Task SaveAsync()
        {
            try
            {
                if (EditUser is null)
                    return;

                if (!ValidateUserNameUniqueness())
                {
                    return;
                }

                if (_password != null)
                {
                    byte[] salt = Argon2Helper.GenerateSalt();
                    EditUser.PasswordSalt = salt;
                    EditUser.Password = Argon2Helper.HashPassword(_password, salt);
                }


                if (EditUser.SysUserId == Guid.Empty)
                {
                    // 新增
                    var insertResult = _sysUserService.InsertSysUsers(new System.Collections.Generic.List<SysUserDto> { EditUser });
                    if (insertResult.IsSuccess)
                    {
                        _notification.Success(string.Format(LanguageManager.Instance["UMV_AddUserSuccessFormat"], EditUser.UserName));
                        AppLogger.Info(string.Format(LanguageManager.Instance["UMV_AddUserSuccessFormat"], EditUser.UserName), category: LogCategory.Security);
                        await RefreshAsync();
                        // 保存后关闭弹窗并清空EditUser
                        IsEditDialogOpen = false;
                        EditUser = null;
                    }
                    else
                    {
                        _notification.Error(string.Format(LanguageManager.Instance["UMV_AddUserErrorFormat"], EditUser.UserName, insertResult.Message));
                        AppLogger.Error(string.Format(LanguageManager.Instance["UMV_AddUserErrorFormat"], EditUser.UserName, insertResult.Message), insertResult.Exception, category: LogCategory.Security);
                    }
                }
                else
                {
                    // 更新
                    var updateResult = _sysUserService.UpdateSysUsers(new System.Collections.Generic.List<SysUserDto> { EditUser });
                    if (updateResult.IsSuccess)
                    {
                        if (EditUser.SysUserId == _sysSharedResources?.NowLoginUser?.SysUserId)
                        {
                            // 修改当前登录用户信息，同步更新
                            _sysSharedResources.NowLoginUser = EditUser;
                        }
                        _notification.Success(string.Format(LanguageManager.Instance["UMV_UpdateUserSuccessFormat"], EditUser.UserName));
                        AppLogger.Info(string.Format(LanguageManager.Instance["UMV_UpdateUserSuccessFormat"], EditUser.UserName), category: LogCategory.Security);
                        await RefreshAsync();
                        // 保存后关闭弹窗并清空EditUser
                        IsEditDialogOpen = false;
                        EditUser = null;
                    }
                    else
                    {
                        _notification.Error(string.Format(LanguageManager.Instance["UMV_UpdateUserErrorFormat"], EditUser.UserName, updateResult.Message));
                        AppLogger.Error(string.Format(LanguageManager.Instance["UMV_UpdateUserErrorFormat"], EditUser.UserName, updateResult.Message), updateResult.Exception, category: LogCategory.Security);
                    }
                }
            }
            catch (Exception ex)
            {
                _notification.Error(string.Format(LanguageManager.Instance["UMV_SaveUserErrorFormat"], ex.Message));
                AppLogger.Error(string.Format(LanguageManager.Instance["UMV_SaveUserErrorFormat"], ex.Message), ex, category: LogCategory.Security);
            }
            finally
            {
                _password = null;
            }
        }

        private async Task DeleteAsync()
        {
            if (SelectedUser is null)
                return;

            System.Windows.MessageBoxResult messageBoxResult = AppFramework.UI.Controls.AntMessageBox.Show(LanguageManager.Instance["UMV_DeleteConfirmMessage"], LanguageManager.Instance["UMV_DeleteConfirmTitle"], System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning);
            if (messageBoxResult == System.Windows.MessageBoxResult.OK)
            {
                var deleteResult = _sysUserService.DeleteSysUsers(new System.Collections.Generic.List<SysUserDto> { SelectedUser });

                if (deleteResult.IsSuccess)
                {
                    _notification.Success(string.Format(LanguageManager.Instance["UMV_DeleteUserSuccessFormat"], SelectedUser.UserName));
                    AppLogger.Info(string.Format(LanguageManager.Instance["UMV_DeleteUserSuccessFormat"], SelectedUser.UserName), category: LogCategory.Security);
                    SelectedUser = null;
                    await RefreshAsync();
                }
                else
                {
                    AppLogger.Error(string.Format(LanguageManager.Instance["UMV_DeleteUserErrorFormat"], SelectedUser.UserName, deleteResult.Message), deleteResult.Exception, category: LogCategory.Security);
                }
            }
        }

        private void OpenResetPasswordDialog()
        {
            if (SelectedUser == null)
                return;
            IsResetPasswordDialogOpen = true;
        }
        #endregion
    }
}
