using System.Collections.ObjectModel;
using System.Windows;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Service.SysUserManage;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.SysUser
{
    public class LoginSettingViewModel : ViewModelBase
    {
        private readonly ISysUserService? _sysUserService;
        private readonly SysSharedResources? _sysSharedResources;
        private readonly INotificationService _notification;
        private SysLoginSettingDto _loginSetting;
        private readonly SemaphoreSlim _saveSemaphore = new(1, 1);
        private SaveButtonState _saveState = SaveButtonState.Default;

        #region 属性
        public SysLoginSettingDto LoginSetting
        {
            get => _loginSetting;
            set => this.RaiseAndSetIfChanged(ref _loginSetting, value);
        }

        public SaveButtonState SaveState
        {
            get => _saveState;
            set => this.RaiseAndSetIfChanged(ref _saveState, value);
        }

        // 保存/重置按钮权限（响应式，随登录状态自动更新）
        private readonly ObservableAsPropertyHelper<bool> _canSave;
        public bool CanSave => _canSave.Value;

        private readonly ObservableAsPropertyHelper<bool> _canReset;
        public bool CanReset => _canReset.Value;

        // 登录设置可编辑性：仅持 EditLoginSetting（超管全量含之，工程师/操作员排除在外）可修改。
        // 工程师=除用户/角色管理与登录设置修改外的全部权限，故临时/扫码身份下本页只读。
        private readonly ObservableAsPropertyHelper<bool> _canEdit;
        public bool CanEdit => _canEdit.Value;

        public ObservableCollection<SysUserDto> Users { get; set; } = new ObservableCollection<SysUserDto>();

        #endregion

        #region 命令
        public ReactiveCommand<RxVoid, RxVoid> LoadSettingsCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> SaveSettingsCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ResetToDefaultCommand { get; }
        #endregion

        public LoginSettingViewModel(IPermissionService permissionService, ISysUserService? sysUserService, SysSharedResources? sysSharedResources, INotificationService notification)
        {
            // G7-2：依赖改为构造函数注入，本 VM 不再从宿主全局容器 pull
            _sysUserService = sysUserService;
            _sysSharedResources = sysSharedResources;
            _notification = notification;
            _loginSetting = new SysLoginSettingDto();

            // 保存/重置/可编辑性统一由“编辑登录设置”权限驱动（工程师等临时身份无此权限 → 只读）。
            _canSave = permissionService.ObservePermission(PermissionType.EditLoginSetting)
                .ToProperty(this, x => x.CanSave);
            _canReset = permissionService.ObservePermission(PermissionType.EditLoginSetting)
                .ToProperty(this, x => x.CanReset);
            _canEdit = permissionService.ObservePermission(PermissionType.EditLoginSetting)
                .ToProperty(this, x => x.CanEdit);

            // 初始化命令（增加共享资源为空保护）
            LoadSettingsCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                if (_sysSharedResources == null)
                {
                    _notification.Error(LanguageManager.Instance["LSV_SharedResourcesNotInitializedLoadError"]);
                    return;
                }
                await LoadSettingsAsync();
            });

            var canSave = LoadSettingsCommand.IsExecuting.Select(x => !x);
            SaveSettingsCommand = ReactiveCommand.CreateFromTask(async () =>
            {
                if (_sysSharedResources == null)
                {
                    _notification.Error(LanguageManager.Instance["LSV_SharedResourcesNotInitializedSaveError"]);
                    return;
                }
                await SaveSettingsAsync();
            }, canSave);

            ResetToDefaultCommand = ReactiveCommand.Create(ResetToDefault);

            // 自动加载设置
            LoadSettingsCommand.Execute().Subscribe();
        }

        /// <summary>
        /// 加载登录设置
        /// </summary>
        private async Task LoadSettingsAsync()
        {
            try
            {
                if (_sysSharedResources == null)
                {
                    _notification.Error(LanguageManager.Instance["LSV_SharedResourcesNotInitializedError"]);
                    return;
                }

                // 加载所有无密码用户
                if (_sysUserService != null)
                {
                    var usersResult = _sysUserService.QueryNoPasswordSysUsers();
                    if (usersResult.IsSuccess && usersResult.Data != null && _sysSharedResources.NowSysLoginSetting.QuitUser != null)
                    {
                        if (!usersResult.Data.Contains(_sysSharedResources.NowSysLoginSetting.QuitUser))
                        {
                            _sysSharedResources.NowSysLoginSetting.QuitUser = usersResult.Data.Find(x => x.UserName.Equals(SysAutoCreatedManager.OperatorUserName)) ?? _sysSharedResources.NowSysLoginSetting.DefaultUser;
                            _sysUserService.UpdateSysLoginSetting(_sysSharedResources.NowSysLoginSetting);
                        }
                        Users.Clear();
                        foreach (var user in usersResult.Data)
                        {
                            Users.Add(user);
                        }
                    }
                }

                // 从全局共享资源读取当前登录设置
                _sysSharedResources.RefreshSysLoginSetting();
                LoginSetting = _sysSharedResources.NowSysLoginSetting.Clone();
                await Task.Delay(1);
            }
            catch (Exception ex)
            {
                _notification.Error(LanguageManager.Instance["LSV_LoadLoginSettingsExceptionPrefix"] + ex.Message);
                AppLogger.Error(LanguageManager.Instance["LSV_LoadLoginSettingsExceptionPrefix"] + ex.Message, ex, category: LogCategory.Security);
            }
        }

        /// <summary>
        /// 保存登录设置
        /// </summary>
        private async Task SaveSettingsAsync()
        {
            await _saveSemaphore.WaitAsync();
            try
            {
                SaveState = SaveButtonState.Saving;
                if (_sysSharedResources == null)
                {
                    _notification.Error(LanguageManager.Instance["LSV_SharedResourcesNotInitializedError"]);
                    SaveState = SaveButtonState.Failed;
                    return;
                }

                // 将设置写入共享资源属性，属性setter中负责持久化保存
                _sysSharedResources.NowSysLoginSetting = LoginSetting;

                SaveState = SaveButtonState.Success;
                _notification.Success(LanguageManager.Instance["LSV_SaveSettingsSuccessText"]);
            }
            catch (Exception ex)
            {
                SaveState = SaveButtonState.Failed;
                _notification.Error(LanguageManager.Instance["LSV_SaveLoginSettingsExceptionPrefix"] + ex.Message);
            }
            finally
            {
                _saveSemaphore.Release();
            }
        }

        /// <summary>
        /// 重置设置为默认值
        /// </summary>
        public void ResetToDefault()
        {
            var result = AppFramework.UI.Controls.AntMessageBox.Show(LanguageManager.Instance["LSV_ResetConfirmMessage"], LanguageManager.Instance["LSV_ResetConfirmTitle"], MessageBoxButton.OKCancel, MessageBoxImage.Question);
            if (result == MessageBoxResult.OK)
            {
                var default_user = _sysUserService?.QuerySysUsers(LanguageManager.Instance["SY_OrdinaryUserName"]);
                if (default_user != null && default_user.IsSuccess)
                {
                    var user = default_user.Data.FirstOrDefault();
                    if (user != null)
                    {
                        LoginSetting = new SysLoginSettingDto
                        {
                            DefaultUser = user,
                            QuitUser = user,
                        };

                        // 确认后自动保存
                        SaveSettingsCommand.Execute().Subscribe();
                    }
                    else
                    {
                        _notification.Error(LanguageManager.Instance["LSV_ResetToDefaultUserNotFoundError"]);
                        AppLogger.Error(LanguageManager.Instance["LSV_ResetToDefaultUserNotFoundError"], category: LogCategory.Security);
                    }
                }
                else
                {
                    _notification.Error(LanguageManager.Instance["LSV_ResetToDefaultExceptionPrefix"] + default_user?.Message);
                    AppLogger.Error(LanguageManager.Instance["LSV_ResetToDefaultExceptionPrefix"] + default_user?.Message, category: LogCategory.Security);
                }
            }
        }
    }
}
