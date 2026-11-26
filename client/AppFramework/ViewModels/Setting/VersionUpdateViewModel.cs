using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using AppFramework.Communication.Server;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Core.Utils;
using AppFramework.Server.Shared.Contracts;
using AppFramework.Server.Shared.Enums;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    /// <summary>
    /// 「关于」页（原版本与更新页，ST-12）：应用信息 + 授权信息 + 检查更新。
    /// <para>
    /// 数据面全部走 <see cref="UpdateClient"/>（REST，复用 ST-11 网关的设备级 JWT），
    /// 可用性由 <see cref="ServerFeatureGate"/> 的离线门禁贯穿（ST-11 规则：仅 Online 开放）：
    /// 离线时检查更新/下载一律禁用，只保留只读的应用信息区。
    /// </para>
    /// 分支只读（需求3）：分支由安装器固化，应用内不再提供切换；换分支 = 用对应 family 安装包重装。
    /// 检查更新会上报本机启用集合，服务端据此自动归入/创建分支。
    /// 下载在后台流式进行（进度经 <see cref="RxApp.MainThreadScheduler"/> 节流回 UI），
    /// sha256 由 <see cref="UpdateClient"/> 按响应头校验。
    /// </summary>
    public class VersionUpdateViewModel : ViewModelBase
    {
        private const string LogSource = "VersionUpdate";

        /// <summary>安装包下载临时目录（{app}\Temp\UpdateDownloads，装完由安装程序侧清理；与 Data 持久数据分开）。</summary>
        private string TempDirectory => Path.Combine(AppPathPlaceholder.TempRootDirectory, "UpdateDownloads");

        /// <summary>增量差异占比阈值：超过此值 = 本地与目标差异过大（sideload/版本漂移），回退全量（方案 §5.4.6）。</summary>
        private const double IncrementalChangeRatioThreshold = 0.6;

        /// <summary>增量下载暂存根目录（{app}\Temp\UpdateStage\{version}）；与更新器 UpdaterConstants 口径一致。</summary>
        private string StagedRootDirectory => Path.Combine(AppPathPlaceholder.TempRootDirectory, "UpdateStage");

        /// <summary>换文件回滚根目录（{app}\Temp\UpdateBackup\{version}）；由更新器拥有，启动侧不删。</summary>
        private string BackupRootDirectory => Path.Combine(AppPathPlaceholder.TempRootDirectory, "UpdateBackup");

        /// <summary>本机更新器目录（{app}\Updater）；改 zip 分发后作为下载解压落地目标。</summary>
        private string UpdaterDirectory => Path.Combine(AppPathPlaceholder.AppRootDirectory, "Updater");

        /// <summary>本机更新器 exe 路径（{app}\Updater\AppFramework.Updater.exe）；缺失 = 无增量能力，回退全量。</summary>
        private string UpdaterExePath => Path.Combine(UpdaterDirectory, "AppFramework.Updater.exe");

        /// <summary>本体主程序 exe（拉起更新器后由其重启的目标）。</summary>
        private string MainExePath => Path.Combine(AppPathPlaceholder.AppRootDirectory, "AppFramework.exe");

        private readonly UpdateClient _updateClient;
        private readonly IServerGateway _gateway;
        private readonly ServerFeatureGate _featureGate;
        private readonly IConfigManager _configManager;
        private readonly INotificationService _notification;

        // 离线门禁回写（ST-11）：ServerFeatureGate 给的是 BCL IObservable<bool>，用内部 IObserver 落地到字段
        // （不引 System.Reactive 的 Select/Subscribe 扩展，避免与 ReactiveUI 的订阅歧义）。
        private bool _isUpdateFeatureOn;
        private bool _isDownloadFeatureOn;

        /// <summary>当前下载的取消源（仅在 IsDownloading 为真期间非空；由 <see cref="CancelDownloadCommand"/> 触发）。</summary>
        private CancellationTokenSource? _downloadCts;

        /// <summary>
        /// 当前下载阶段的可读文案（更新器 / 增量文件 / 安装包）。字节进度回调是三段共用的，
        /// 不标注就只报“正在下载 12 / 62 MB”，操作者分不清在下更新器还是在下差异文件。
        /// null = 尚未进入任一阶段（沿用无阶段的旧文案）。
        /// </summary>
        private string? _downloadPhase;

        public VersionUpdateViewModel(UpdateClient updateClient, IServerGateway gateway, ServerFeatureGate featureGate, IConfigManager configManager, INotificationService notification)
        {
            _updateClient = updateClient;
            _gateway = gateway;
            _featureGate = featureGate;
            _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
            _notification = notification;

            // 门禁订阅（含初始值）：功能可用性变 → 抬属性 → 命令 CanExecute 自动重算
            featureGate.IsFeatureEnabled(ServerFeature.CheckUpdate)
                .Subscribe(new ObserverAdapter<bool>(on => { _isUpdateFeatureOn = on; RaiseGateChanged(); }));
            featureGate.IsFeatureEnabled(ServerFeature.InstallerDownload)
                .Subscribe(new ObserverAdapter<bool>(on => { _isDownloadFeatureOn = on; RaiseGateChanged(); }));

            // 应用信息页的连接状态文案：直接跟网关状态流（回 UI 线程写属性）。
            // 同时记住最近一次状态：文案是「状态 → 当前语言」的映射，切语言时状态流不会再发一次，
            // 只靠它赋值的话页面会停在切换前的语言（见下方语言订阅）。
            gateway.ObserveState()
                .Subscribe(new ObserverAdapter<ServerConnectionState>(state =>
                {
                    _serverState = state;
                    ServerStateText = ServerStateTextOf(state);
                }));

            CheckUpdateCommand = ReactiveCommand.CreateFromTask(CheckUpdateAsync, this.WhenAnyValue(x => x.CanCheckUpdate));
            // 下载按钮：门禁放行 且 已确认有更新 且 未在下载中
            DownloadAndInstallCommand = ReactiveCommand.CreateFromTask(DownloadAndInstallAsync, this.WhenAnyValue(x => x.CanDownloadAndInstall));
            // 取消下载：只在下载中可点（CanExecute 直接取 IsDownloading，无需再叠离线门禁：能开始下载本身就已在线）。
            // 取消后 IsDownloading 落回 false ⇒ CanDownloadAndInstall 恢复为真，用户可直接点原下载按钮人工重试。
            CancelDownloadCommand = ReactiveCommand.Create(() => _downloadCts?.Cancel(), this.WhenAnyValue(x => x.IsDownloading));

            // 页标题含产品名 + 本地化文案：语言切换后必须重拼，否则页眉会停在切换前的语言。
            // 服务器状态文案同理（它是状态到文案的映射，必须按新语言重新映射一次）。
            // 本 VM 是单例，订阅跟随进程生命周期（与网关状态订阅同口径）。
            PageTitle = BuildPageTitle();
            LanguageManager.Instance.PropertyChanged += (_, _) =>
            {
                PageTitle = BuildPageTitle();
                ServerStateText = ServerStateTextOf(_serverState);
            };
        }

        /// <summary>检查更新可用性（离线门禁）。</summary>
        public bool CanCheckUpdate => _isUpdateFeatureOn;

        /// <summary>下载并安装可用性：门禁放行 且 有可用更新 且 未在下载中。</summary>
        public bool CanDownloadAndInstall => _isDownloadFeatureOn && HasUpdate && !IsDownloading;

        private void RaiseGateChanged()
        {
            // 调用方（ObserverAdapter）已回 UI 线程，这里直接抬属性即可
            this.RaisePropertyChanged(nameof(CanCheckUpdate));
            this.RaisePropertyChanged(nameof(CanDownloadAndInstall));
        }

        #region Tab1 应用信息（只读）

        private string _pageTitle = string.Empty;

        /// <summary>页标题「关于 {产品名}」（键 <c>MW_AboutTitle</c>）：语言切换时随产品名一起重算。</summary>
        public string PageTitle
        {
            get => _pageTitle;
            private set => this.RaiseAndSetIfChanged(ref _pageTitle, value);
        }

        /// <summary>产品名（AppInfoStore 全局事实，与状态栏应用信息卡片同源）。</summary>
        public string ProductName => AppInfoStore.Current.ProductName;

        /// <summary>版本号。</summary>
        public string Version => AppInfoStore.Current.Version;

        /// <summary>更新时间。</summary>
        public string UpdateTime => AppInfoStore.Current.UpdateTime;

        /// <summary>版本说明（可空，空时页面上整行不显示）。</summary>
        public string Description => AppInfoStore.Current.Description;

        private string _runTimeText = string.Empty;
        /// <summary>运行时长（与状态栏左下角同源：<see cref="AppRuntime"/> 的起点与格式化口径）。</summary>
        public string RunTimeText
        {
            get => _runTimeText;
            private set => this.RaiseAndSetIfChanged(ref _runTimeText, value);
        }

        /// <summary>最近一次网关状态（切语言时据此重算文案，不依赖状态流再发一次）。</summary>
        private ServerConnectionState _serverState = ServerConnectionState.Offline;

        private string _serverStateText = string.Empty;
        /// <summary>服务器连接状态文案（在线/离线/连接中/未启用），由网关状态流驱动。</summary>
        public string ServerStateText
        {
            get => _serverStateText;
            private set
            {
                if (System.Windows.Application.Current?.Dispatcher.CheckAccess() == true)
                {
                    this.RaiseAndSetIfChanged(ref _serverStateText, value);
                }
                else
                {
                    // BeginInvoke：观察器回调可能来自后台线程，不能同步阻 UI
                    System.Windows.Application.Current?.Dispatcher.BeginInvoke(new Action(() => this.RaiseAndSetIfChanged(ref _serverStateText, value)));
                }
            }
        }

        private string _currentBranchText = string.Empty;
        /// <summary>当前版本分支（本地裁剪配置为准，离线也能显示）。</summary>
        public string CurrentBranchText
        {
            get => _currentBranchText;
            private set => this.RaiseAndSetIfChanged(ref _currentBranchText, value);
        }

        #endregion

        #region Tab2 检查更新

        private UpdateCheckState _checkState = UpdateCheckState.Idle;
        /// <summary>检查更新状态机（页面按值切换提示区与按钮可用性）。</summary>
        public UpdateCheckState CheckState
        {
            get => _checkState;
            private set
            {
                this.RaiseAndSetIfChanged(ref _checkState, value);
                this.RaisePropertyChanged(nameof(IsChecking));
                this.RaisePropertyChanged(nameof(HasUpdate));
                // 命令 CanExecute 只监听 CanDownloadAndInstall：漏抬这一项会让“下载并安装”在查出新版本后仍永久禁用
                this.RaisePropertyChanged(nameof(CanDownloadAndInstall));
            }
        }

        /// <summary>是否正在检查（页面上“检查更新”按钮转圈用）。</summary>
        public bool IsChecking => CheckState == UpdateCheckState.Checking;

        /// <summary>是否有可用更新（驱动下载区可见性）。</summary>
        public bool HasUpdate => CheckState == UpdateCheckState.UpdateAvailable;

        private string _latestVersion = string.Empty;
        /// <summary>服务端最新版本号。</summary>
        public string LatestVersion
        {
            get => _latestVersion;
            private set => this.RaiseAndSetIfChanged(ref _latestVersion, value);
        }

        private string _releaseNotes = string.Empty;
        /// <summary>版本说明。</summary>
        public string ReleaseNotes
        {
            get => _releaseNotes;
            private set => this.RaiseAndSetIfChanged(ref _releaseNotes, value);
        }

        private string _updateStatusText = string.Empty;
        /// <summary>状态提示（无更新/失败原因/离线提示）。</summary>
        public string UpdateStatusText
        {
            get => _updateStatusText;
            private set => this.RaiseAndSetIfChanged(ref _updateStatusText, value);
        }

        private SaveButtonState _checkUpdateState = SaveButtonState.Default;
        /// <summary>检查更新按钮状态（SaveButtonControl：Saving 转圈 / Success 对勾 / Failed 叉号，
        /// 停留后由控件自行回 Default，绑定期 TwoWay 把复位写回来）。</summary>
        public SaveButtonState CheckUpdateState
        {
            get => _checkUpdateState;
            set => this.RaiseAndSetIfChanged(ref _checkUpdateState, value);
        }

        private CheckUpdateResponse? _checkResponse;

        /// <summary>增量检查结果（需求 1/7）：承载更新器/本体两条独立生命周期与清单/回退地址，供下载编排。</summary>
        private CheckUpdateIncrementalResponse? _incrementalResponse;

        private double _downloadPercent;
        /// <summary>下载百分比（0-100）；服务端未给长度时为 -1（进度条走不确定态）。</summary>
        public double DownloadPercent
        {
            get => _downloadPercent;
            private set
            {
                this.RaiseAndSetIfChanged(ref _downloadPercent, value);
                this.RaisePropertyChanged(nameof(IsDownloadIndeterminate));
            }
        }

        private string _downloadText = string.Empty;
        /// <summary>下载进度文案（已下载/总大小）。</summary>
        public string DownloadText
        {
            get => _downloadText;
            private set => this.RaiseAndSetIfChanged(ref _downloadText, value);
        }

        private bool _isDownloading;
        /// <summary>是否正在下载（下载中禁用重复点击）。</summary>
        public bool IsDownloading
        {
            get => _isDownloading;
            private set
            {
                this.RaiseAndSetIfChanged(ref _isDownloading, value);
                this.RaisePropertyChanged(nameof(CanDownloadAndInstall));
                this.RaisePropertyChanged(nameof(IsDownloadIndeterminate));
            }
        }

        /// <summary>服务端未给 Content-Length 时进度条走不确定态。</summary>
        public bool IsDownloadIndeterminate => IsDownloading && _downloadPercent < 0;

        #endregion

        #region 命令

        public ReactiveCommand<RxVoid, RxVoid> CheckUpdateCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> DownloadAndInstallCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> CancelDownloadCommand { get; }

        #endregion

        /// <summary>每次从状态栏入口进入本页时刷新只读区（版本类字段是静态事实，分支/运行时长会变）。</summary>
        public void Refresh()
        {
            RefreshRunTime();
            VersionBranchSettings settings = ReadBranchSettings();
            CurrentBranchText = string.IsNullOrWhiteSpace(settings.CurrentBranchDisplayName)
                ? settings.CurrentBranch
                : $"{settings.CurrentBranch}（{settings.CurrentBranchDisplayName}）";
        }

        /// <summary>拼页标题：{0} = 产品名；文案键缺失时回退到中文默认写法，页眉不出现空白。</summary>
        private static string BuildPageTitle() =>
            string.Format(System.Globalization.CultureInfo.CurrentCulture, T("MW_AboutTitle", "关于 {0}"), AppInfoStore.Current.ProductName);

        /// <summary>仅刷新运行时长（页面打开期间由视图秒级定时器周期调用；与状态栏同源 <see cref="AppRuntime"/>）。</summary>
        public void RefreshRunTime()
        {
            RunTimeText = AppRuntime.FormatElapsed(DateTime.Now - AppRuntime.StartedAt);
        }

        private async Task<RxVoid> CheckUpdateAsync()
        {
            CheckState = UpdateCheckState.Checking;
            CheckUpdateState = SaveButtonState.Saving;
            UpdateStatusText = T("VU_Checking", "正在检查更新…");
            try
            {
                string? updaterVersion = ReadLocalUpdaterVersion();
                IncrementalCheckOutcome outcome = await _updateClient.CheckUpdateIncrementalAsync(updaterVersion).ConfigureAwait(true);
                CheckUpdateIncrementalResponse? resp = outcome.Response;
                // 只有“本体有新版本”才算发现新版本：HasUpdaterUpdate 是增量换文件的前置步骤，跟随本体更新一起执行；
                // 单独出现时既没有可下载的本体包（FallbackInstallerUrl/清单均为空），也不能把当前版本当成新版本报给用户。
                bool hasAppUpdate = resp?.HasUpdate == true;

                switch (outcome.State)
                {
                    case UpdateCheckState.UpdateAvailable when hasAppUpdate && resp is not null:
                        _incrementalResponse = resp;
                        _checkResponse = null;
                        CheckState = UpdateCheckState.UpdateAvailable;
                        LatestVersion = resp.LatestVersion;
                        ReleaseNotes = resp.ReleaseNotes ?? string.Empty;
                        UpdateStatusText = T("VU_UpdateFound", "发现新版本");
                        CheckUpdateState = SaveButtonState.Success;
                        break;

                    case UpdateCheckState.UpdateAvailable:
                        // 检查成功但本体已最新（可能仅更新器待更新：它会随下次本体更新自动升级，本页不提供单独下载入口）
                        _incrementalResponse = resp;
                        ResetUpdateDetails();
                        CheckState = UpdateCheckState.UpToDate;
                        UpdateStatusText = T("VU_UpToDate", "当前已是最新版本");
                        CheckUpdateState = SaveButtonState.Success;
                        break;

                    case UpdateCheckState.UpToDate:
                        ResetUpdateDetails();
                        CheckState = UpdateCheckState.UpToDate;
                        UpdateStatusText = T("VU_UpToDate", "当前已是最新版本");
                        CheckUpdateState = SaveButtonState.Success;
                        break;

                    case UpdateCheckState.Offline:
                        ResetUpdateDetails();
                        CheckState = UpdateCheckState.Offline;
                        UpdateStatusText = T("VU_OfflineHint", "服务器未连接，无法检查更新");
                        CheckUpdateState = SaveButtonState.Failed;
                        break;

                    default:
                        ResetUpdateDetails();
                        CheckState = UpdateCheckState.Failed;
                        UpdateStatusText = string.Format(T("VU_CheckFailed", "检查更新失败：{0}"), outcome.ErrorMessage);
                        CheckUpdateState = SaveButtonState.Failed;
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                CheckState = UpdateCheckState.Idle;
                UpdateStatusText = T("VU_CheckCancelled", "检查已取消");
                CheckUpdateState = SaveButtonState.Failed;
            }
            finally
            {
                if (CheckState == UpdateCheckState.Checking)
                {
                    CheckState = UpdateCheckState.Idle;
                }

                // 漏网异常兜底：各分支都已落 Success/Failed，仍是 Saving 说明异常穿过了 switch/catch，
                // 补置 Failed 让按钮从转圈复位，绝不永久卡在进行态
                if (CheckUpdateState == SaveButtonState.Saving)
                {
                    CheckUpdateState = SaveButtonState.Failed;
                }
            }

            return RxVoid.Default;
        }

        private async Task<RxVoid> DownloadAndInstallAsync()
        {
            CheckUpdateIncrementalResponse? resp = _incrementalResponse;
            if (resp is null)
            {
                _notification.Warning(T("VU_NoDownloadUrl", "没有可用的安装包下载地址"));
                return RxVoid.Default;
            }
            if (!resp.HasUpdate)
            {
                // 防御：仅更新器可更新时没有可下载的本体包（正常流程按钮已禁用，走不到这里）
                _notification.Info(T("VU_UpToDate", "当前已是最新版本"));
                return RxVoid.Default;
            }

            IsDownloading = true;
            DownloadPercent = 0;
            DownloadText = T("VU_Downloading", "正在下载…");
            var progress = new Progress<DownloadProgress>(ApplyDownloadProgress);
            // 取消源逐次新建：旧实例 Dispose 后不可复用，而下载可以反复发起
            CancellationTokenSource cts = _downloadCts = new();
            CancellationToken ct = cts.Token;

            try
            {
                // 增量优先：满足条件则下差异文件 + 拉起更新器，返回 true 代表本次不再走全量。
                // 任一步不满足增量条件（无清单/本地无更新器/差异过大/下载校验失败）返回 false → 回退全量。
                bool handled = await TryIncrementalUpdateAsync(resp, progress, ct).ConfigureAwait(true);
                if (!handled)
                {
                    await FullInstallerUpdateAsync(resp, progress, ct).ConfigureAwait(true);
                }
            }
            catch (OperationCanceledException)
            {
                // 取消链：下载器已保留 .partial 与 resume-state，这里只复位进度与文案（不弹错）
                DownloadPercent = 0;
                DownloadText = T("VU_DownloadCancelled", "下载已取消");
            }
            finally
            {
                IsDownloading = false;
                _downloadPhase = null;
                _downloadCts?.Dispose();
                _downloadCts = null;
            }

            return RxVoid.Default;
        }

        /// <summary>
        /// 增量更新尝试（需求 1/2/5/7）：先更更新器→再下清单算差异→下载差异文件到 <c>Temp\UpdateStage\{version}</c>
        /// →写 manifest/delete-list →拉起更新器并退出本体。返回 true 表示本次已处理（成功/已最新），不需回退全量；
        /// 返回 false 表示不满足增量条件或失败 → 由调用方回退全量。取消会抛出（不回退）。
        /// </summary>
        private async Task<bool> TryIncrementalUpdateAsync(CheckUpdateIncrementalResponse resp, IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            // 前置：本体需更新且有清单 + 按文件模板；且本地存在更新器（否则无法换文件 → 回退全量，需求6首次装机）
            if (!resp.HasUpdate || string.IsNullOrWhiteSpace(resp.ManifestUrl) || string.IsNullOrWhiteSpace(resp.FileUrlTemplate))
            {
                return false;
            }
            if (!File.Exists(UpdaterExePath))
            {
                AppLogger.Warn("本地缺少更新器，增量不可用，改用全量安装（首装/旧版）", LogSource, category: LogCategory.External);
                return false;
            }

            // 1) 先更新更新器（若需要）：失败则无法保证换文件器可靠 → 回退全量
            if (resp.HasUpdaterUpdate && resp.Updater is not null)
            {
                DownloadText = T("VU_UpdatingUpdater", "正在更新更新器…");
                _downloadPhase = T("VU_PhaseUpdater", "正在下载更新器");
                ResumeDownloadResult ur = await _updateClient
                    .DownloadUpdaterAsync(resp.Updater.DownloadUrl, UpdaterDirectory, resp.Updater.Sha256, progress, ct)
                    .ConfigureAwait(true);
                if (!ur.Success)
                {
                    AppLogger.Warn($"更新器更新失败，改用全量安装：{ur.ErrorMessage}", LogSource, category: LogCategory.External);
                    return false;
                }
            }

            // 2) 下载清单 → 本地索引算差异（content-addressed 比对）
            UpdateManifestDto? manifest = await _updateClient.DownloadManifestAsync(resp.ManifestUrl!, ct).ConfigureAwait(true);
            if (manifest is null || manifest.Entries.Length == 0)
            {
                AppLogger.Warn("增量清单为空/下载失败，改用全量安装", LogSource, category: LogCategory.External);
                return false;
            }

            // 产品线防线（严重 bug 的客户端兜底）：带授权({family}-lic)与不带授权({family})是两种独立软件，
            // 其二进制按 LicenseGuard 编译期物理裁剪（授权服务/授权页整段剔除），核心 dll/exe 哈希必然不同。
            // 若服务端把「另一条授权变体」的清单/文件下发给本机（旧服务端按集合等价把 -lic 折叠进非 -lic 分支，
            // 因授权变体的模块/硬件集合按基础模板原样复制，永远等价），换文件会把本机授权二进制就地覆盖 →
            // 更新后掉成非授权版。故落地前用「清单分支的授权侧」对撞「本机产品身份键的授权侧」，
            // 不一致就拒绝（返回 true 表已处理、不回退全量：全量安装同样会装错产品线，正确做法是修服务端/传对的包）。
            if (AppBranchIdentity.IsLicensedKey(manifest.Branch) != AppBranchIdentity.IsLicensed)
            {
                AppLogger.Warn(
                    string.Format(System.Globalization.CultureInfo.CurrentCulture,
                        "拒绝跨授权产品线增量更新：清单分支={0}，本机身份={1}", manifest.Branch, AppBranchIdentity.Current),
                    LogSource, category: LogCategory.External);
                DownloadPercent = 0;
                DownloadText = string.Empty;
                _notification.Error(T("VU_CrossLinePackageRefused", "服务端返回的更新包属于另一条产品线（授权/非授权），为避免授权丢失已拒绝更新，请联系管理员核对发布分支"));
                return true;
            }

            var indexer = new LocalFileIndexService();
            UpdateDiff diff = indexer.ComputeDiff(manifest, ct);

            if (diff.IsEmpty)
            {
                // 本地已与目标清单一致：视为已最新，不拉起更新器（防误报）
                DownloadPercent = 100;
                DownloadText = T("VU_LocalAlreadyLatest", "本地文件已是目标版本");
                _notification.Info(T("VU_LocalAlreadyLatest", "本地文件已是目标版本"));
                return true;
            }

            double ratio = (double)diff.DownloadEntries.Count / Math.Max(1, manifest.Entries.Length);
            if (ratio > IncrementalChangeRatioThreshold)
            {
                AppLogger.Warn(string.Format(System.Globalization.CultureInfo.CurrentCulture, "增量差异比例 {0:P0} 超阈值，改用全量安装", ratio), LogSource, category: LogCategory.External);
                return false;
            }

            // 3) 下载差异文件到暂存（断点续传，每个完成即校验）
            _downloadPhase = T("VU_PhaseFiles", "正在下载增量文件");
            DownloadText = string.Format(T("VU_DownloadingFilesStart", "{0}（{1} 个）…"), _downloadPhase, diff.DownloadEntries.Count);
            string stagedDir = Path.Combine(StagedRootDirectory, resp.LatestVersion);
            UpdateFilesDownloadResult fr = await _updateClient
                .DownloadUpdateFilesAsync(diff.DownloadEntries, resp.FileUrlTemplate!, stagedDir, progress, ct)
                .ConfigureAwait(true);
            if (!fr.Success)
            {
                AppLogger.Warn($"增量文件下载/校验失败，改用全量安装：{fr.ErrorMessage}", LogSource, category: LogCategory.External);
                return false;
            }

            // 4) 写 manifest.json + delete-list.json 到暂存（更新器契约：清单 = 暂存中待落地的文件集，故只写差异条目）
            WriteStagedManifestFiles(diff.BuildStagedManifest(manifest), diff.DeleteRelativePaths, stagedDir);

            // 5) 拉起更新器 + 优雅退出本体
            DownloadPercent = 100;
            DownloadText = string.Format(T("VU_IncrementalReady", "增量下载完成（{0} 个文件），正在拉起更新器…"), fr.DownloadedCount);
            return LaunchUpdaterAndExit(stagedDir, resp.LatestVersion);
        }

        /// <summary>全量安装回退（与既有链路行为一致）：下载校验安装包 → 静默拉起 Setup → 退出本体。</summary>
        private async Task FullInstallerUpdateAsync(CheckUpdateIncrementalResponse resp, IProgress<DownloadProgress> progress, CancellationToken ct)
        {
            string? url = resp.FallbackInstallerUrl ?? _checkResponse?.InstallerDownloadUrl;
            if (string.IsNullOrWhiteSpace(url))
            {
                _notification.Warning(T("VU_NoDownloadUrl", "没有可用的安装包下载地址"));
                return;
            }

            _downloadPhase = T("VU_PhaseInstaller", "正在下载安装包");
            DownloadText = _downloadPhase;

            Directory.CreateDirectory(TempDirectory);
            InstallerDownloadResult result = await _updateClient
                .DownloadInstallerAsync(url, TempDirectory, progress, ct)
                .ConfigureAwait(true);

            if (!result.Verified || result.FilePath is null)
            {
                DownloadPercent = 0;
                DownloadText = string.Empty;
                _notification.Error(string.Format(
                    T("VU_DownloadFailed", "下载或校验失败：{0}"),
                    result.ErrorMessage ?? T("VU_Sha256Mismatch", "安装包完整性校验失败")));
                return;
            }

            DownloadPercent = 100;
            DownloadText = string.Format(T("VU_DownloadDone", "下载完成（{0}），sha256 校验通过"), FormatSize(result.SizeBytes));

            // 启动安装程序（ST-16 联动）：静默拉起；本应用随即优雅退出以释放文件锁。
            try
            {
                var psi = new ProcessStartInfo(result.FilePath)
                {
                    UseShellExecute = true,
                    // 产品身份键（§15）：带授权版与不带授权版是两种独立软件（不同安装目录/ARP/更新分支），
                    // 所以 /FAMILY 只传家族（full/torque/hipot），另用 /LICENSEGUARD 告知安装包要装哪个变体；
                    // 两者都不会把 "-lic" 当成家族值（否则安装器找不到该家族而直接失败）。
                    Arguments = $"/SP- /NORESTART /SUPPRESSMSGBOXES /FAMILY={AppBranchIdentity.Family} /LICENSEGUARD={(AppBranchIdentity.IsLicensed ? 1 : 0)}"
                };
                Process.Start(psi);
                _notification.Info(T("VU_InstallLaunched", "安装程序已启动，完成后请重启应用"));
                ScheduleShutdown();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"启动安装包失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
                _notification.Warning(string.Format(T("VU_InstallLaunchFailed", "无法启动安装程序：{0}"), ex.Message));
            }
        }

        /// <summary>拉起独立更新器（传换文件契约参数），随后退出本体释放文件锁。失败返回 false（回退全量）。</summary>
        private bool LaunchUpdaterAndExit(string stagedDir, string version)
        {
            try
            {
                string manifestPath = Path.Combine(stagedDir, "manifest.json");
                string backupDir = Path.Combine(BackupRootDirectory, version);
                // 命令行契约与 UpdaterConstants 对齐（跨端约定，字符串就近复制以零引用更新器工程）。
                // --branch 传**产品身份键**（= AppBranchIdentity.Current，如 full-lic）：
                // 更新器用它推导与主程序同键的互斥量名，传错了就会等错进程/写错目录。
                // 目录参必须走 QuoteArg：AppRootDirectory（= AppContext.BaseDirectory）结尾自带分隔符，
                // 直接拼成 --target "D:\App\" 时，Windows argv 解析把 \" 当转义引号 —— 引号不闭合，
                // 其后的 --staged/--manifest 被并进同一个参数吞掉，更新器遂报“缺少必需参数”。
                string args =
                    $"--target {QuoteArg(AppPathPlaceholder.AppRootDirectory)} "
                    + $"--staged {QuoteArg(stagedDir)} "
                    + $"--manifest {QuoteArg(manifestPath)} "
                    + $"--wait-pid {Environment.ProcessId} "
                    + $"--exe {QuoteArg(MainExePath)} "
                    + $"--branch {QuoteArg(AppBranchIdentity.Current)} "
                    + $"--rollback-dir {QuoteArg(backupDir)}";
                var psi = new ProcessStartInfo(UpdaterExePath, args) { UseShellExecute = true };
                Process.Start(psi);
                _notification.Info(T("VU_UpdaterLaunched", "更新器已启动，将换文件后自动重启应用"));
                ScheduleShutdown();
                return true;
            }
            catch (Exception ex)
            {
                AppLogger.Error($"拉起更新器失败：{ex.Message}", ex, LogSource, category: LogCategory.External);
                _notification.Warning(string.Format(T("VU_UpdaterLaunchFailed", "无法启动更新器：{0}"), ex.Message));
                return false;
            }
        }

        /// <summary>
        /// 包成命令行引号参数，并去掉结尾的目录分隔符（盘根 <c>C:\</c> 例外：去掉后 <c>C:</c> 语义变成
        /// “C 盘当前目录”，故保留）。引号内的反斜杠紧跟闭引号会被当作转义引号，这是必须去尾分隔符的原因。
        /// </summary>
        private static string QuoteArg(string? value)
        {
            string v = (value ?? string.Empty).Trim();
            if (v.Length > 1)
            {
                string trimmed = v.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (trimmed.Length >= 2 && trimmed[^1] == ':')
                {
                    trimmed = v;
                }
                v = trimmed;
            }
            return $"\"{v}\"";
        }

        /// <summary>延时让更新器/安装进程先起步，再关本应用释放 {app} 文件占用（走正常关闭链，含互斥体释放）。</summary>
        private static void ScheduleShutdown()
        {
            _ = Task.Delay(1500).ContinueWith(_ =>
            {
                var dispatcher = System.Windows.Application.Current?.Dispatcher;
                if (dispatcher is not null && !dispatcher.HasShutdownStarted)
                {
                    dispatcher.Invoke(App.AppShutdown);
                }
            }, TaskScheduler.Default);
        }

        /// <summary>
        /// 把暂存清单与删除清单写入暂存目录（更新器按 <c>manifest.json</c> 校验换文件、按 <c>delete-list.json</c> 软删）。
        /// 入参必须是 <see cref="UpdateDiff.BuildStagedManifest"/> 派生的差异清单，而不是服务端全量清单 ——
        /// 全量清单会要求本地未变（因而未下载）的文件也躺在暂存里，预校验会直接判死。
        /// </summary>
        private static void WriteStagedManifestFiles(UpdateManifestDto manifest, IReadOnlyList<string> deleteRelativePaths, string stagedDir)
        {
            Directory.CreateDirectory(stagedDir);
            // Web 默认 = camelCase：schemaVersion/branch/version/gitCommit/generatedAt/entries[path,sha256,size]，与更新器清单镜像一致
            var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
            File.WriteAllText(Path.Combine(stagedDir, "manifest.json"), JsonSerializer.Serialize(manifest, options));
            File.WriteAllText(Path.Combine(stagedDir, "delete-list.json"), JsonSerializer.Serialize(deleteRelativePaths, options));
        }

        /// <summary>读本地更新器版本（<c>FileVersionInfo</c>）；缺失/异常返回 null（服务端据此判断先更更新器或回退全量）。</summary>
        private string? ReadLocalUpdaterVersion()
        {
            try
            {
                if (!File.Exists(UpdaterExePath))
                {
                    return null;
                }
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(UpdaterExePath);
                string? v = info.FileVersion ?? info.ProductVersion;
                return string.IsNullOrWhiteSpace(v) ? null : v;
            }
            catch (Exception ex)
            {
                AppLogger.Warn($"读取本地更新器版本失败：{ex.Message}", LogSource, category: LogCategory.External);
                return null;
            }
        }

        private VersionBranchSettings ReadBranchSettings()
        {
            try
            {
                return _configManager.Get<VersionBranchSettings>();
            }
            catch (Exception ex)
            {
                AppLogger.Error($"读取版本分支配置失败：{ex.Message}", ex, LogSource, category: LogCategory.Config);
                return new VersionBranchSettings();
            }
        }

        private void ResetUpdateDetails()
        {
            _checkResponse = null;
            _incrementalResponse = null;
            LatestVersion = string.Empty;
            ReleaseNotes = string.Empty;
            DownloadPercent = 0;
            DownloadText = string.Empty;
        }

        /// <summary>进度回调（Progress&lt;T&gt; 投递到构造它的 UI 线程，可直接写绑定属性）。</summary>
        private void ApplyDownloadProgress(DownloadProgress progress)
        {
            DownloadPercent = progress.Percent;
            string? phase = _downloadPhase;
            if (phase is not null)
            {
                // 带阶段：“正在下载更新器：12.3 MB / 61.9 MB”（总字节未知时只报已下量）
                DownloadText = progress.TotalBytes > 0
                    ? string.Format(T("VU_DownloadProgressPhase", "{0}：{1} / {2}"), phase,
                        FormatSize(progress.DownloadedBytes), FormatSize(progress.TotalBytes))
                    : string.Format(T("VU_DownloadProgressPhaseBytes", "{0}：{1}"), phase,
                        FormatSize(progress.DownloadedBytes));
                return;
            }

            DownloadText = progress.TotalBytes > 0
                ? string.Format(T("VU_DownloadProgressPercent", "正在下载 {0} / {1}"), FormatSize(progress.DownloadedBytes), FormatSize(progress.TotalBytes))
                : string.Format(T("VU_DownloadProgressBytes", "正在下载 {0}"), FormatSize(progress.DownloadedBytes));
        }

        private string ServerStateTextOf(ServerConnectionState state) => state switch
        {
            ServerConnectionState.Online => T("SIP_ServerOnline", "已连接"),
            ServerConnectionState.Connecting => T("SIP_ServerConnecting", "连接中"),
            ServerConnectionState.Disabled => T("SIP_ServerDisabled", "未启用"),
            _ => T("SIP_ServerOffline", "未连接"),
        };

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

            public void OnError(Exception error) => AppLogger.Error($"版本与更新页观察器异常：{error.Message}", error, LogSource, category: LogCategory.External);

            public void OnCompleted()
            {
                // 网关退出时完流，无需处理
            }
        }
    }
}
