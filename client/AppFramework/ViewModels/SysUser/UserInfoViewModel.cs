using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Data.Service.SysUserManage;
using AppFramework.Entity.SysUserManage.Dto;
using AppFramework.Services;
using AppFramework.View.SysUser;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.SysUser
{
    public class UserInfoViewModel : ViewModelBase
    {
        private readonly ISysUserService? _sysUserService;
        private readonly SysSharedResources? _sysSharedResources;
        private readonly INavigationService _navigation;

        private SysUserDto? _sysUser;
        private string _lockedUserName = string.Empty;
        private bool _isUserAvailable = false;
        private bool _hasCustomAvatar = false;
        private bool _showGravatar = false;
        private bool _isUserInfoEditing = false;
        private bool _isOtherInfoEditing = false;

        // 绑定属性
        public SysUserDto? SysUser
        {
            get => _sysUser;
            set
            {
                this.RaiseAndSetIfChanged(ref _sysUser, value);
                if (value != null)
                {
                    _lockedUserName = value.UserName;
                }
                UpdateComputedProperties();
            }
        }

        public bool IsUserAvailable
        {
            get => _isUserAvailable;
            private set => this.RaiseAndSetIfChanged(ref _isUserAvailable, value);
        }

        public bool HasCustomAvatar
        {
            get => _hasCustomAvatar;
            private set => this.RaiseAndSetIfChanged(ref _hasCustomAvatar, value);
        }

        public bool ShowGravatar
        {
            get => _showGravatar;
            private set => this.RaiseAndSetIfChanged(ref _showGravatar, value);
        }

        // 分区编辑状态（用于分割线按钮控制），退出编辑时自动保存
        public bool IsUserInfoEditing
        {
            get => _isUserInfoEditing;
            set
            {
                var previous = _isUserInfoEditing;
                this.RaiseAndSetIfChanged(ref _isUserInfoEditing, value);
                if (previous && !value)
                {
                    AutoSaveOnExitEdit();
                }
            }
        }

        public bool IsOtherInfoEditing
        {
            get => _isOtherInfoEditing;
            set
            {
                var previous = _isOtherInfoEditing;
                this.RaiseAndSetIfChanged(ref _isOtherInfoEditing, value);
                if (previous && !value)
                {
                    AutoSaveOnExitEdit();
                }
            }
        }

        // 命令
        public ReactiveCommand<RxVoid, RxVoid> SaveCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> CancelEditCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> AvatarSettingsCommand { get; }

        public UserInfoViewModel(ISysUserService? sysUserService, SysSharedResources? sysSharedResources, INavigationService navigation)
        {
            // G7-2：依赖改为构造函数注入，模态窗解析收敛到 INavigationService，本 VM 不再直触宿主全局容器
            _sysUserService = sysUserService;
            _sysSharedResources = sysSharedResources;
            _navigation = navigation;

            // 监听 SysSharedResources.NowLoginUser 的变化：切换用户、头像/资料保存后都要回读。
            // 旧实现只在 SysUserId 相同时更新，切到另一个账号后本页会一直停留在上一位用户。
            if (_sysSharedResources != null)
            {
                _sysSharedResources.LoginUserChanged += (_, _) => RefreshFromLoginUser();
            }

            SaveCommand = ReactiveCommand.Create(() =>
            {
                if (!IsUserAvailable || _sysUserService is null || SysUser is null) return;
                // 强制保持用户名不变
                SysUser.UserName = _lockedUserName;
                var result = _sysUserService.UpdateSysUsers(new List<SysUserDto> { SysUser });
                if (result.IsSuccess)
                {
                    if (_sysSharedResources?.NowLoginUser != null && _sysSharedResources.NowLoginUser.SysUserId == SysUser.SysUserId)
                    {
                        _sysSharedResources.NowLoginUser = SysUser;
                    }
                }
                else
                {
                }
            });

            CancelEditCommand = ReactiveCommand.Create(() =>
            {
                if (_sysSharedResources?.NowLoginUser != null && SysUser != null && _sysSharedResources.NowLoginUser.SysUserId == SysUser.SysUserId)
                {
                    SysUser = _sysSharedResources.NowLoginUser;
                }
                // 回读为同一实例时 RaiseAndSetIfChanged 不触发，仍需显式通知以丢弃编辑未保存的显示值
                this.RaisePropertyChanged(nameof(SysUser));
            });

            AvatarSettingsCommand = ReactiveCommand.Create(() =>
            {
                // 顶栏头像页由 LoginUserInfoView 在基类构造后才注入 SysUser（时序兜底）：
                // 若共享资源已持有当前登录人，先回读再判定可用性，避免点击静默无响应。
                if (!IsUserAvailable && _sysSharedResources?.NowLoginUser != null)
                {
                    SysUser = _sysSharedResources.NowLoginUser;
                }

                if (!IsUserAvailable)
                {
                    AppLogger.Warn("Open avatar settings skipped: current user is unavailable.", "UserInfoViewModel", category: LogCategory.UserAction);
                    return;
                }

                try
                {
                    var view = _navigation.ResolveView<AvatarSettingsView>();
                    if (view is null)
                    {
                        AppLogger.Warn("Open avatar settings failed: AvatarSettingsView is not registered.", "UserInfoViewModel", category: LogCategory.UserAction);
                        return;
                    }

                    view.ShowDialog();
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"Failed to open avatar settings: {ex.Message}", ex, category: LogCategory.UserAction);
                }
            });
        }

        /// <summary>
        /// 从共享登录态回读当前用户。页面每次重新显示时调用：
        /// 用户资料可能在别处被改过而登录对象引用未变，必须显式通知 SysUser 让绑定重新取值。
        /// </summary>
        public void RefreshFromLoginUser()
        {
            if (_sysSharedResources is null)
            {
                return;
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.CheckAccess())
            {
                ApplyLoginUser();
                return;
            }
            // 服务器账号/密钥登录会在后台线程改 NowLoginUser，属性变更必须回到 UI 线程。
            _ = dispatcher.InvokeAsync(ApplyLoginUser);
        }

        private void ApplyLoginUser()
        {
            SysUser = _sysSharedResources!.NowLoginUser;
            this.RaisePropertyChanged(nameof(SysUser));
        }

        private void UpdateComputedProperties()
        {
            IsUserAvailable = SysUser != null && SysUser.SysUserId != Guid.Empty;
            HasCustomAvatar = IsUserAvailable && !string.IsNullOrEmpty(SysUser!.Avatar);
            ShowGravatar = IsUserAvailable && !HasCustomAvatar;
        }

        // 退出编辑时自动保存到服务端
        private void AutoSaveOnExitEdit()
        {
            try
            {
                if (!IsUserAvailable || SysUser is null)
                    return;

                // 保证用户名不变
                SysUser.UserName = _lockedUserName;
                // 复用现有保存命令
                SaveCommand?.Execute(RxVoid.Default).Subscribe();
                // SysUserDto 是无通知的 POCO：TextBox 就地改写属性后，只读 TextBlock 仍显示绑定时读到的旧值。
                // 这里就 SysUser 抛一次变更，让所有 SysUser.* 绑定链重新求值，退出编辑即刻刷新显示（无需切页）。
                this.RaisePropertyChanged(nameof(SysUser));
            }
            catch (Exception ex)
            {
                // 保存用户信息失败重新获取用户信息
                AppLogger.Error(LanguageManager.Instance["UIV_SaveUserInfoFailedPrefixLog"], ex, category: LogCategory.Security);
                CancelEditCommand?.Execute(RxVoid.Default).Subscribe();
            }
        }
    }
}
