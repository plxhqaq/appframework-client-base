using System.Collections.ObjectModel;
using System.Windows;
using AppFramework.Communication.Server;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Module;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.Server.Shared.Identity;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.Services.Backup;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 配置与档案备份页（ST-13）：把本地配置/档案上传服务端备份，并从服务端历史中手动恢复。
    /// <para>
    /// 数据面全部走 <see cref="IBackupCoordinator"/>（App 层编排，内部复用 <see cref="BackupClient"/> 的 REST 上下载），
    /// 可用性由 <see cref="ServerFeatureGate"/> 的离线门禁贯穿（ST-11 规则：仅 Online 开放 <see cref="ServerFeature.BackupPush"/>）：
    /// 离线时上传/列表/恢复三个动作一律禁用。恢复还叠加“本机待机”前置——非待机时不允许覆盖在用配置/档案。
    /// </para>
    /// 服务端主动下发（Hub PushConfig）与指令重启由协调器后台处理，不经本页面；本页只是人工入口的补充。
    /// </summary>
    public class BackupViewModel : ViewModelBase
    {
        private const string LogSource = "BackupView";

        private readonly IBackupCoordinator _coordinator;
        private readonly IProfileManager _profileManager;
        private readonly ITestModuleRegistry? _moduleRegistry;
        private readonly ServerFeatureGate _featureGate;
        private readonly INotificationService _notification;

        // 离线门禁回写（ST-11）：ServerFeatureGate 给的是 BCL IObservable<bool>，用内部 IObserver 落地到字段
        private bool _isBackupFeatureOn;

        private string _uploadStatusText = string.Empty;
        private string _listStatusText = string.Empty;

        // 上传按钮状态（ST-13）：经 SaveButtonControl 同槽显示“上传中/成功/失败”，不再用文字行内提示。
        private SaveButtonState _configUploadState = SaveButtonState.Default;
        private SaveButtonState _profileUploadState = SaveButtonState.Default;

        public BackupViewModel(
            IBackupCoordinator coordinator,
            IProfileManager profileManager,
            ServerFeatureGate featureGate,
            INotificationService notification,
            ITestModuleRegistry? moduleRegistry = null)
        {
            _coordinator = coordinator;
            _profileManager = profileManager;
            _moduleRegistry = moduleRegistry;
            _featureGate = featureGate;
            _notification = notification;

            featureGate.IsFeatureEnabled(ServerFeature.BackupPush)
                .Subscribe(new ObserverAdapter<bool>(on => { _isBackupFeatureOn = on; RaiseGateChanged(); }));

            UploadConfigCommand = ReactiveCommand.CreateFromTask(UploadConfigAsync, this.WhenAnyValue(x => x.CanBackup));
            UploadProfilesCommand = ReactiveCommand.CreateFromTask(UploadProfilesAsync,
                this.WhenAnyValue(x => x.CanBackup, x => x.HasSelectedProfile, (a, b) => a && b));
            LoadBackupsCommand = ReactiveCommand.CreateFromTask(LoadBackupsAsync, this.WhenAnyValue(x => x.CanBackup));
            RestoreCommand = ReactiveCommand.CreateFromTask<BackupItemViewModel, RxVoid>(RestoreAsync, this.WhenAnyValue(x => x.CanBackup));

            RebuildProfiles();
        }

        /// <summary>上传/列表/恢复可用性（离线门禁）。</summary>
        public bool CanBackup => _isBackupFeatureOn;

        /// <summary>是否已勾选至少一个档案（驱动“上传档案”按钮）。</summary>
        public bool HasSelectedProfile
        {
            get
            {
                foreach (ProfileItemViewModel item in ProfileItems)
                {
                    if (item.IsSelected)
                    {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>本机当前是否待机（非待机时恢复会被协调器拒绝，页面据此给提示）。</summary>
        public bool IsIdleNow => _coordinator.IsIdleNow;

        /// <summary>待机状态文案（卡片展示，随进入页面快照刷新）。</summary>
        public string IdleStateText => IsIdleNow
            ? T("BK_StateIdle", "待机中（可恢复）")
            : T("BK_StateBusy", "运行中（不可恢复）");

        #region 档案选择

        /// <summary>本机档案清单（DataGrid 多选上传，行内含档案信息）。</summary>
        public ObservableCollection<ProfileItemViewModel> ProfileItems { get; } = [];

        private string ResolveModuleText(string? moduleId)
        {
            if (string.IsNullOrEmpty(moduleId))
            {
                return LanguageManager.Instance["ARC_ModuleUncategorized"];
            }

            ITestModuleDescriptor? module = _moduleRegistry?.Get(moduleId);
            return module is not null ? LanguageManager.Instance[module.DisplayNameKey] : moduleId;
        }

        private void RebuildProfiles()
        {
            ProfileItems.Clear();
            foreach (string name in _profileManager.GetAllProfileNames().OrderBy(n => n, StringComparer.OrdinalIgnoreCase))
            {
                TestProfile? profile = _profileManager.GetProfile(name);
                var item = ProfileItemViewModel.FromProfile(profile, name, ResolveModuleText(profile?.ModuleId));
                item.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(ProfileItemViewModel.IsSelected))
                    {
                        this.RaisePropertyChanged(nameof(HasSelectedProfile));
                    }
                };
                ProfileItems.Add(item);
            }
        }

        #endregion

        #region 上传

        /// <summary>上传区提示（统一在顶部状态卡片展示的成功/失败信息；“上传中”由按钮自己转圈，不占本文案）。</summary>
        public string UploadStatusText
        {
            get => _uploadStatusText;
            private set => this.RaiseAndSetIfChanged(ref _uploadStatusText, value);
        }

        /// <summary>配置上传按钮状态（双向绑到 SaveButtonControl：Saving 转圈 / Success 对勾 / Failed 叉号）。</summary>
        public SaveButtonState ConfigUploadState
        {
            get => _configUploadState;
            set => this.RaiseAndSetIfChanged(ref _configUploadState, value);
        }

        /// <summary>档案上传按钮状态（同上）。</summary>
        public SaveButtonState ProfileUploadState
        {
            get => _profileUploadState;
            set => this.RaiseAndSetIfChanged(ref _profileUploadState, value);
        }

        public ReactiveCommand<RxVoid, RxVoid> UploadConfigCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> UploadProfilesCommand { get; }

        private async Task<RxVoid> UploadConfigAsync()
        {
            ConfigUploadState = SaveButtonState.Saving;
            try
            {
                BackupUploadResult result = await _coordinator.UploadConfigAsync().ConfigureAwait(true);
                UploadStatusText = result.Success
                    ? string.Format(T("BK_UploadConfigDone", "配置备份已上传（{0}）"), result.Backup?.Name ?? string.Empty)
                    : string.Format(T("BK_UploadFailed", "上传失败：{0}"), result.ErrorMessage ?? string.Empty);
                ConfigUploadState = result.Success ? SaveButtonState.Success : SaveButtonState.Failed;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"上传配置备份失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
                UploadStatusText = string.Format(T("BK_UploadFailed", "上传失败：{0}"), ex.Message);
                ConfigUploadState = SaveButtonState.Failed;
            }
            return RxVoid.Default;
        }

        private async Task<RxVoid> UploadProfilesAsync()
        {
            var names = ProfileItems.Where(p => p.IsSelected).Select(p => p.Name).ToList();
            if (names.Count == 0)
            {
                _notification.Warning(T("BK_NoProfileSelected", "请先勾选要备份的档案"));
                return RxVoid.Default;
            }

            ProfileUploadState = SaveButtonState.Saving;
            try
            {
                BackupUploadResult result = await _coordinator.UploadProfilesAsync(names).ConfigureAwait(true);
                UploadStatusText = result.Success
                    ? string.Format(T("BK_UploadProfilesDone", "档案备份已上传（{0} 个）"), names.Count)
                    : string.Format(T("BK_UploadFailed", "上传失败：{0}"), result.ErrorMessage ?? string.Empty);
                ProfileUploadState = result.Success ? SaveButtonState.Success : SaveButtonState.Failed;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"上传档案备份失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
                UploadStatusText = string.Format(T("BK_UploadFailed", "上传失败：{0}"), ex.Message);
                ProfileUploadState = SaveButtonState.Failed;
            }
            return RxVoid.Default;
        }

        #endregion

        #region 历史与恢复

        /// <summary>本设备上传的备份历史（服务端返回后按 <see cref="IBackupCoordinator.GetSelfContext"/> 过滤）。</summary>
        public ObservableCollection<BackupItemViewModel> MyBackups { get; } = [];

        /// <summary>同分支同版本其他设备上传的备份历史（可手动恢复到本机，需确定确认）。</summary>
        public ObservableCollection<BackupItemViewModel> PeerBackups { get; } = [];

        /// <summary>列表区提示（离线/失败/为空）。</summary>
        public string ListStatusText
        {
            get => _listStatusText;
            private set => this.RaiseAndSetIfChanged(ref _listStatusText, value);
        }

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            private set => this.RaiseAndSetIfChanged(ref _isLoading, value);
        }

        private SaveButtonState _reloadListState = SaveButtonState.Default;
        /// <summary>刷新列表按钮状态（SaveButtonControl：Saving 转圈 / Success 对勾 / Failed 叉号，
        /// 停留后控件自行回 Default，绑定 TwoWay 把复位写回）。</summary>
        public SaveButtonState ReloadListState
        {
            get => _reloadListState;
            set => this.RaiseAndSetIfChanged(ref _reloadListState, value);
        }

        public ReactiveCommand<RxVoid, RxVoid> LoadBackupsCommand { get; }
        public ReactiveCommand<BackupItemViewModel, RxVoid> RestoreCommand { get; }

        private async Task<RxVoid> LoadBackupsAsync()
        {
            IsLoading = true;
            ReloadListState = SaveButtonState.Saving;
            ListStatusText = T("BK_ListLoading", "正在获取备份列表…");
            try
            {
                // 一次拉 “本账号可见的跨设备全量列表”，客户端侧按 self 身份三元组分组；
                // 避免两次往返与两次中间页的加载闪烁（ListAsync 与 ListAllVisibleAsync 服务同一 URL，仅多寡不同）。
                IReadOnlyList<BackupDto> all = await _coordinator.ListAllVisibleAsync(null).ConfigureAwait(true);
                BackupDeviceContext self = _coordinator.GetSelfContext();
                string selfBranch = BranchNames.Normalize(self.Branch);

                MyBackups.Clear();
                PeerBackups.Clear();
                int skippedForeign = 0;
                foreach (BackupDto dto in all)
                {
                    // 本设备 + 本分支才算“我的备份”：同一台 PC 上其它分支的备份不得出现在本分支列表里
                    // （同机多分支配置串扰防护；空分支按 default 等价）。
                    bool isMine = self.InstallationId.HasValue
                        && dto.InstallationId == self.InstallationId
                        && BranchNames.Same(dto.Branch, selfBranch);
                    bool isPeerSameEnv = !isMine
                        && dto.InstallationId.HasValue
                        && BranchNames.Same(dto.Branch, selfBranch)
                        && string.Equals(dto.FrameworkVersion, self.FrameworkVersion, StringComparison.Ordinal);
                    if (isMine)
                    {
                        MyBackups.Add(new BackupItemViewModel(dto, isPeer: false));
                    }
                    else if (isPeerSameEnv)
                    {
                        PeerBackups.Add(new BackupItemViewModel(dto, isPeer: true));
                    }
                    else
                    {
                        skippedForeign++;
                    }
                }

                int visible = MyBackups.Count + PeerBackups.Count;
                if (visible == 0)
                {
                    ListStatusText = T("BK_NoBackups", "服务端暂无本机备份记录");
                }
                else
                {
                    string format = T("BK_BackupsLoaded", "已获取 {0} 条备份（本设备 {1}，同环境其他设备 {2}）");
                    ListStatusText = string.Format(format, visible, MyBackups.Count, PeerBackups.Count);
                    if (skippedForeign > 0)
                    {
                        ListStatusText += string.Format(T("BK_SkippedForeignSuffix", "（已屏蔽 {0} 条不同分支或版本的备份）"), skippedForeign);
                    }
                }
                // 获取动作成功即算对勾（空列表也是服务端的有效回答），与列表内容解耦
                ReloadListState = SaveButtonState.Success;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"获取备份列表失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
                ListStatusText = string.Format(T("BK_ListFailed", "获取列表失败：{0}"), ex.Message);
                ReloadListState = SaveButtonState.Failed;
            }
            finally
            {
                IsLoading = false;
            }
            return RxVoid.Default;
        }

        private async Task<RxVoid> RestoreAsync(BackupItemViewModel? target)
        {
            if (target is null)
            {
                return RxVoid.Default;
            }

            // 待机前置：非待机（正在测试）恢复会覆盖在用配置/档案，直接拦截并提示
            if (!IsIdleNow)
            {
                _notification.Warning(T("BK_NotIdleCannotRestore", "设备正在运行测试，非待机状态不能恢复；请停止后重试。"));
                return RxVoid.Default;
            }

            MessageBoxResult confirm = AppFramework.UI.Controls.AntMessageBox.Show(
                string.Format(T("BK_RestoreConfirmText", "确定用备份“{0}”（{1}）覆盖本机当前{2}？此操作会替换现有配置/档案。"),
                    target.Name, target.KindText, target.KindText),
                T("BK_RestoreConfirmTitle", "恢复确认"),
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (confirm != MessageBoxResult.Yes)
            {
                return RxVoid.Default;
            }

            ListStatusText = T("BK_Restoring", "正在恢复…");
            try
            {
                BackupApplyResult result = await _coordinator.RestoreFromServerAsync(target.Dto).ConfigureAwait(true);
                if (result.Success)
                {
                    ListStatusText = result.Message ?? T("BK_RestoreDone", "恢复完成");
                    _notification.Success(result.Message ?? T("BK_RestoreDone", "恢复完成"));
                    // 配置类恢复后部分设置需重启生效；由用户自行决定，不强制重启
                    RebuildProfiles();
                }
                else
                {
                    ListStatusText = string.Format(T("BK_RestoreFailed", "恢复失败：{0}"), result.Message ?? string.Empty);
                    _notification.Error(ListStatusText);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error($"恢复备份失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
                ListStatusText = string.Format(T("BK_RestoreFailed", "恢复失败：{0}"), ex.Message);
                _notification.Error(ListStatusText);
            }
            return RxVoid.Default;
        }

        #endregion

        /// <summary>每次进入本页刷新（门禁/待机快照/档案清单可能已变）。</summary>
        public void Refresh()
        {
            RebuildProfiles();
            this.RaisePropertyChanged(nameof(IsIdleNow));
            this.RaisePropertyChanged(nameof(IdleStateText));
            this.RaisePropertyChanged(nameof(HasSelectedProfile));
        }

        private void RaiseGateChanged()
        {
            this.RaisePropertyChanged(nameof(CanBackup));
        }

        /// <summary>取本地化文案；键缺失时回退调用点自带的中文，保证页面不出现空白。</summary>
        private static string T(string key, string fallback)
        {
            string text = LanguageManager.Instance[key];
            return string.IsNullOrEmpty(text) ? fallback : text;
        }

        /// <summary>
        /// BCL 观察器薄适配：把 <see cref="IObservable{T}"/> 接到委托上，回调统一回 UI 线程执行。
        /// 不用 System.Reactive 的 Subscribe(Action) 扩展：本工程编译图里它会与 ReactiveUI 的订阅扩展产生歧义。
        /// </summary>
        private sealed class ObserverAdapter<T> : IObserver<T>
        {
            private readonly Action<T> _onNext;

            public ObserverAdapter(Action<T> onNext) => _onNext = onNext;

            public void OnNext(T value) => ExecuteOnUIThread(() => _onNext(value));

            public void OnError(Exception error) => AppLogger.Error($"备份页观察器异常：{error.Message}", error, LogSource, category: LogCategory.External);

            public void OnCompleted()
            {
                // 网关退出时完流，无需处理
            }
        }
    }

    /// <summary>
    /// 档案多选条目：承载 DataGrid 展示列（名称/模块/修改时间/版本/描述）与勾选态。
    /// 勾选变化回抬宿主 VM 的 <see cref="BackupViewModel.HasSelectedProfile"/>（驱动“上传档案”按钮）。
    /// </summary>
    public class ProfileItemViewModel : ViewModelBase
    {
        /// <summary>由档案实例构建展示行；<paramref name="profile"/> 为 null（列表名无对应实体）时退化为仅名称。</summary>
        public static ProfileItemViewModel FromProfile(TestProfile? profile, string fallbackName, string moduleText = "")
        {
            if (profile is null)
            {
                return new ProfileItemViewModel { Name = fallbackName };
            }

            return new ProfileItemViewModel
            {
                Name = profile.ProfileName,
                ModuleText = moduleText,
                ModifiedAtText = profile.ModifiedAt.ToString("yyyy-MM-dd HH:mm:ss"),
                VersionText = $"v{profile.Version}",
                Description = profile.Description ?? string.Empty
            };
        }

        public string Name { get; private init; } = string.Empty;
        public string ModuleText { get; private init; } = string.Empty;
        public string ModifiedAtText { get; private init; } = string.Empty;
        public string VersionText { get; private init; } = string.Empty;
        public string Description { get; private init; } = string.Empty;

        private bool _isSelected;
        public bool IsSelected
        {
            get => _isSelected;
            set => this.RaiseAndSetIfChanged(ref _isSelected, value);
        }
    }

    /// <summary>
    /// 备份历史条目：包装服务端 <see cref="BackupDto"/>，附带面向列表展示的派生文本。
    /// <paramref name="isPeer"/> 标记同分支同版本的“其他设备”备份，列表时带归属设备名徒章。
    /// </summary>
    public class BackupItemViewModel : ViewModelBase
    {
        public BackupItemViewModel(BackupDto dto, bool isPeer)
        {
            Dto = dto;
            IsPeer = isPeer;
        }

        /// <summary>服务端原始数据（恢复时直接回传协调器）。</summary>
        public BackupDto Dto { get; }

        /// <summary>是否属于“同分支同版本其他设备”分组（驱动设备名徒章可见性）。</summary>
        public bool IsPeer { get; }

        public string Name => Dto.Name;
        public string KindText => Dto.Kind == BackupPayloadKind.Config
            ? T("BK_KindConfig", "配置")
            : T("BK_KindProfile", "档案");
        public string CreatedAtText => Dto.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string SizeText => FormatSize(Dto.SizeBytes);
        public string VersionText => Dto.FrameworkVersion;

        /// <summary>徒章文本：仅对等分组的条目且服务端回了设备名时非空。</summary>
        public string DeviceNameText => IsPeer ? (Dto.NodeName ?? string.Empty) : string.Empty;
        public bool HasDeviceName => IsPeer && !string.IsNullOrEmpty(Dto.NodeName);

        private static string T(string key, string fallback)
        {
            string text = LanguageManager.Instance[key];
            return string.IsNullOrEmpty(text) ? fallback : text;
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0)
            {
                return "0 B";
            }

            string[] units = ["B", "KB", "MB", "GB", "TB"];
            int index = 0;
            double value = bytes;
            while (value >= 1024 && index < units.Length - 1)
            {
                value /= 1024;
                index++;
            }
            return string.Format(index == 0 ? "{0:0} {1}" : "{0:0.##} {1}", value, units[index]);
        }
    }
}
