using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using AppFramework.Communication.Server;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.Collections;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Core.Utils;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Entity.SysUserManage.Dto;
using AppFramework.Module;
using AppFramework.Server.Shared.Enums;
using AppFramework.Service.Login;
using AppFramework.Services;
using AppFramework.UI.Controls.Models;
using AppFramework.UI.Notifications;
using AppFramework.View;
using AppFramework.View.Archive;
using AppFramework.View.DataManagement;
using AppFramework.View.Device;
using AppFramework.View.History;
using AppFramework.View.Home;
using AppFramework.View.Samples;
using AppFramework.View.Setting;
using AppFramework.View.SysUser;
using AppFramework.ViewModels.Logging;
using AppFramework.ViewModels.SysUser;
using ReactiveUI;
using ReactiveUI.Primitives;
using ReactiveUI.Primitives.Signals;
using MediaBrush = System.Windows.Media.Brush;
using MediaBrushes = System.Windows.Media.Brushes;

namespace AppFramework.ViewModels
{
    public class MainViewModel : ViewModelBase
    {
        private readonly IAppLogger _logger;
        private readonly IConfigManager _configManager;
        private readonly INotificationService _notification;
        private readonly IPermissionService? _permissionService;
        private readonly LoginViewModel? _loginViewModel;
        private readonly SysSharedResources? _sysSharedResources;
        private readonly ILoginService? _loginService;
        // G7-3：按 Type 的视图解析收敛到 INavigationService，本 VM 不再直触全局容器
        private readonly INavigationService _navigation;
        private string lastUserName = string.Empty;
        private string nowPageName = "HomeMenuItem";
        private bool isRefreshPage = true;

        // 使用ReactiveUI的属性和Signal
        private readonly Signal<object> _currentViewSubject = new();
        private readonly ObservableAsPropertyHelper<object?> _currentView;
        public object? CurrentView => _currentView.Value;

        // 登录状态相关属性
        private bool _isLoggedIn;
        public bool IsLoggedIn
        {
            get => _isLoggedIn;
            set => ExecuteOnUIThread(() => { this.RaiseAndSetIfChanged(ref _isLoggedIn, value); });
        }

        private string _currentUserName = string.Empty;
        public string CurrentUserName
        {
            get => _currentUserName;
            set => ExecuteOnUIThread(() => { this.RaiseAndSetIfChanged(ref _currentUserName, value); });
        }

        private string _currentUserRole = string.Empty;
        public string CurrentUserRole
        {
            get => _currentUserRole;
            set => ExecuteOnUIThread(() => { this.RaiseAndSetIfChanged(ref _currentUserRole, value); });
        }

        private bool _isCustomAvatarAvailable;
        public bool IsCustomAvatarAvailable
        {
            get => _isCustomAvatarAvailable;
            set => ExecuteOnUIThread(() => { this.RaiseAndSetIfChanged(ref _isCustomAvatarAvailable, value); });
        }

        private string _customAvatarPath = string.Empty;
        public string CustomAvatarPath
        {
            get => _customAvatarPath;
            set => ExecuteOnUIThread(() => { this.RaiseAndSetIfChanged(ref _customAvatarPath, value); });
        }

        /// <summary>
        /// 日志列表（阶段 1 性能优化 A3）：由原来的 ObservableCollection + 逐条 Add/RemoveAt
        /// 改为 RangeObservableCollection + 100ms 攒窗批量 AddRange，降低高频日志下的 UI 通知风暴。
        /// Error/Fatal 级日志不走攒窗、立即 flush；<see cref="_logAggregator"/> 只负责队列与判定。
        /// </summary>
        public RangeObservableCollection<LogEntry> Logs { get; } = [];

        /// <summary>侧栏菜单分组（随登录状态/页面权限/语言变化重建，由 BuildMenuGroups 构建）
        /// 阶段 1 A3：改为 RangeObservableCollection，BuildMenuGroups 内部的 Clear+多次 Add 会打包为单次 Reset通知。</summary>
        public RangeObservableCollection<SideMenuGroupModel> MenuGroups { get; } = [];

        // 阶段 1（性能优化 A3）：日志 100ms 攒窗 + Error/Fatal 立即刷。
        // 不直接处理调度——由 DispatcherTimer 周期触发的 FlushPendingLogs 统一处理 UI 侧。
        private readonly LogBatchAggregator<LogEntry> _logAggregator =
            new(entry => entry.Level >= LogLevel.Error);
        private readonly DispatcherTimer _logFlushTimer = new()
        {
            Interval = TimeSpan.FromMilliseconds(100),
        };

        private string _menuSearchText = string.Empty;
        /// <summary>
        /// 侧栏菜单搜索关键词（透传：过滤在 SideBarControl 内完成，本属性只供跳转时把同一份文本交给视图层定位）。
        /// 跳转后不清关键词：用户可继续点下一个结果，点清空叉才恢复全量。
        /// </summary>
        public string MenuSearchText
        {
            get => _menuSearchText;
            set
            {
                if (_menuSearchText == value)
                {
                    return;
                }

                _menuSearchText = value;

                // 用户真正开始搜索才建页面文案索引（读几十份 BAML 的开销不该摊到启动/登录上）；
                // 构建在后台线程进行，期间侧栏只转圈不过滤，建完再自动补跑一次搜索
                if (value.Trim().Length > 0)
                {
                    EnsurePageTextIndexAsync();
                }

                this.RaisePropertyChanged(nameof(MenuSearchText));
            }
        }

        /// <summary>
        /// 宿主自有页面导航表：导航键 → 页面类型（模块页另见 <see cref="_menuPageTypes"/> 合并）。
        /// </summary>
        private static readonly IReadOnlyDictionary<string, Type> HostMenuPageTypes = new Dictionary<string, Type>
        {
            ["HomeMenuItem"] = typeof(HomeView),
            ["DeviceHomeMenuItem"] = typeof(DeviceHomeView),
            ["ArchiveSettingMenuItem"] = typeof(ArchiveSettingView),
            ["DataStatisticsMenuItem"] = typeof(DataStatisticsView),
            ["RecordQueryMenuItem"] = typeof(RecordQueryView),
            ["SoftwareSettingMenuItem"] = typeof(SoftwareSettingView),
            ["ConnectionSettingMenuItem"] = typeof(ConnectionSettingView),
            ["ExternalIntegrationMenuItem"] = typeof(ExternalIntegrationSettingsView),
            ["HardwareSettingMenuItem"] = typeof(HardwareSettingView),
            ["DataManagementMenuItem"] = typeof(DataManagementView),
            // 宿主统一设备调试页：单一入口同屏聚合全部工位卡片（卡片由各模块描述符贡献）
            ["DeviceDebugMenuItem"] = typeof(DeviceDebugView),
            // ST-12 「关于」页：进导航表并进「系统与帮助」侧栏分组（见 BuildMenuGroups）
            ["VersionUpdateMenuItem"] = typeof(VersionUpdateView),
            // ST-13 配置与档案备份页：进导航表并进「数据与备份」侧栏分组（见 BuildMenuGroups）
            ["BackupMenuItem"] = typeof(BackupView),
            // ST-14 客户端文档页：进导航表并进「系统与帮助」侧栏分组（见 BuildMenuGroups）
            ["DocumentsMenuItem"] = typeof(DocumentsView),
            ["LoginSetting"] = typeof(UserLoginSettingView),
#if DEBUG
            // UI 组合组件样例页（仅调试构建）：入口在「系统与帮助」分组
            ["UiComponentSampleMenuItem"] = typeof(UiComponentSampleView),
#endif
        };

        /// <summary>测试模块注册表（模块页导航/菜单贡献；未注册时为空清单）</summary>
        private readonly ITestModuleRegistry? _moduleRegistry;

        /// <summary>
        /// 菜单导航表（宿主页 + 各模块贡献页合并）：导航键 → 页面类型。导航（ExecuteSelectCmd）与页面文案索引共用这一张表：
        /// 宿主页只在这里加一行，模块页由描述符 Pages 运行时贡献，不会出现“能跳转但搜不到”或反过来的两处不一致。
        /// </summary>
        private IReadOnlyDictionary<string, Type> _menuPageTypes = HostMenuPageTypes;

        /// <summary>模块页导航键前缀（模块页菜单项 Key = Module:{ModuleId}:{组键}）</summary>
        private const string ModulePageKeyPrefix = "Module:";

        /// <summary>合并宿主与全部模块贡献页的导航表（模块 View 由各自 RegisterServices 登记 DI，导航时按类型解析）</summary>
        private static IReadOnlyDictionary<string, Type> BuildMergedMenuPageTypes(ITestModuleRegistry? moduleRegistry)
        {
            if (moduleRegistry is null)
            {
                return HostMenuPageTypes;
            }

            Dictionary<string, Type> merged = new(HostMenuPageTypes, StringComparer.Ordinal);
            foreach (ITestModuleDescriptor module in moduleRegistry.Modules)
            {
                foreach (ModulePageDescriptor page in module.Pages)
                {
                    merged[$"{ModulePageKeyPrefix}{module.ModuleId}:{page.MenuGroupKey}"] = page.ViewType;
                }
            }

            return merged;
        }

        /// <summary>
        /// 全站页面文案索引：首次搜索时才构建，且整段在后台线程跑（见 <see cref="EnsurePageTextIndexAsync"/>）。
        /// 非 null 即已发起过，天然去重 —— 逐字输入不会排队出一串构建任务。
        /// </summary>
        private Task<PageTextIndex>? _pageTextIndexTask;

        private bool _isMenuSearchIndexLoading;
        /// <summary>页面文案索引正在后台构建：侧栏据此在搜索框显示加载圈，并在建好前暂不执行过滤</summary>
        public bool IsMenuSearchIndexLoading
        {
            get => _isMenuSearchIndexLoading;
            private set => this.RaiseAndSetIfChanged(ref _isMenuSearchIndexLoading, value);
        }

        private int _menuSearchFilterRevision;
        /// <summary>
        /// 索引就绪的“版本号”：建完 +1。侧栏绑这个值并据此重跑一次过滤 ——
        /// 关键词从始至终没变，绑定不会再触发任何回调，不抬版本号搜索就永远停在加载态。
        /// </summary>
        public int MenuSearchFilterRevision
        {
            get => _menuSearchFilterRevision;
            private set => this.RaiseAndSetIfChanged(ref _menuSearchFilterRevision, value);
        }

        /// <summary>取某导航键对应页面的文案键；索引尚未构建时给空集合（此时搜索退化成只匹配标题）</summary>
        private IReadOnlyList<string> PageTextKeysOf(string menuKey)
        {
            return _pageTextIndexTask is { IsCompletedSuccessfully: true }
                ? _pageTextIndexTask.Result.GetKeys(menuKey)
                : [];
        }

        /// <summary>
        /// 首次搜索时发起一次后台构建，完成后回到 UI 线程把文案键补挂到已在屏的菜单节点上
        /// （菜单重建时由 AddMenuGroup 直接取），并抬一次过滤版本号让侧栏补跑被挡住的这次搜索。
        /// 构建失败只记日志：搜索退化成“只匹配标题”，与索引未建时同语义，不该为增强功能弹错。
        /// </summary>
        private void EnsurePageTextIndexAsync()
        {
            if (_pageTextIndexTask is not null)
            {
                return;
            }

            IsMenuSearchIndexLoading = true;
            Task<PageTextIndex> task = Task.Run(() => PageTextIndex.Build(_menuPageTypes));
            _pageTextIndexTask = task;

            // 本工程 UI 线程有同步上下文（WPF DispatcherSynchronizationContext），从当前线程取才能把收尾排回 UI 线程
            task.ContinueWith(_ =>
            {
                try
                {
                    if (!task.IsCompletedSuccessfully)
                    {
                        _logger.Error($"{LanguageManager.Instance["SY_LoadText"]}{LanguageManager.Instance["SY_PageText"]} index build failed: {task.Exception?.GetBaseException().Message}", task.Exception!, "System", category: LogCategory.System);
                        return;
                    }

                    PageTextIndex index = task.Result;
                    foreach (SideMenuGroupModel group in MenuGroups)
                    {
                        foreach (SideMenuNodeModel item in group.Items)
                        {
                            item.PageTextKeys = index.GetKeys(item.Key);
                        }
                    }

                    MenuSearchFilterRevision++;
                }
                finally
                {
                    IsMenuSearchIndexLoading = false;
                }
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        private IReadOnlyList<string> _searchMatchedPageKeys = [];
        /// <summary>
        /// 本次搜索命中的页面键序列（按菜单显示顺序，由 SideBarControl 过滤时回写，清空关键词时为空表）。
        /// 只在 UI 线程读写，故不做通知：本属性只给“下一条/上一条命中页”查表用。
        /// </summary>
        public IReadOnlyList<string> SearchMatchedPageKeys
        {
            get => _searchMatchedPageKeys;
            set => _searchMatchedPageKeys = value ?? [];
        }

        /// <summary>当前页面键：视图层据此判断“下一条是否还在本页”</summary>
        public string CurrentMenuKey => nowPageName;

        /// <summary>
        /// 沿命中页序列相对当前页走一步（delta = +1 下一条、-1 上一条，越界回绕）并导航过去。
        /// 返回 false 表示没有“别的页”可去（序列为空、或下一站就是当前页）：调用方应在本页内回绕，
        /// 不要靠同键重复导航来“刷新”——那会白重建一次页面，且内容实例未变时定位也不会重新发起。
        /// 导航走 <see cref="ExecuteSelectCmd"/> 本体，因此未登录守卫、页面权限、未保存确认这些既有拦截一并复用。
        /// </summary>
        public bool TryNavigateToRelativeMatchedPage(int delta)
        {
            IReadOnlyList<string> keys = SearchMatchedPageKeys;
            if (keys.Count == 0 || delta == 0)
            {
                return false;
            }

            int current = IndexOfKey(keys, nowPageName);
            if (current < 0)
            {
                // 当前页不在命中序列里（从别处进来的）：从序列首（正向）或尾（反向）开始走
                current = delta > 0 ? -1 : keys.Count;
            }

            int next = (current + delta) % keys.Count;
            if (next < 0)
            {
                next += keys.Count;
            }

            string target = keys[next];
            if (target == nowPageName)
            {
                return false;
            }

            ExecuteSelectCmd(target);
            return true;
        }

        /// <summary>在只读列表里按下标找值（IReadOnlyList 没有 IndexOf，序列很短，直接扫）</summary>
        private static int IndexOfKey(IReadOnlyList<string> keys, string value)
        {
            for (int i = 0; i < keys.Count; i++)
            {
                if (string.Equals(keys[i], value, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>
        /// 页面内文本定位请求：ViewModel 不认识视觉树，只在导航完成后把关键词发出去，
        /// 遍历/滚动/命中标记由宿主窗口（唯一看得到 ContentControl 的地方）接手处理。
        /// </summary>
        public IInteraction<string, RxVoid> LocateTextRequested { get; } = new Interaction<string, RxVoid>();

        // 使用ReactiveCommand
        public ReactiveCommand<string, RxVoid> SelectCmd { get; }
        public ReactiveCommand<RxVoid, RxVoid> ClearLogsCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> OpenLogDirectoryCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> OpenHistoryLogCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> LoginCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> LogoutCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> LogswitchCommand { get; }
        public ReactiveCommand<RxVoid, RxVoid> ShowUserLoginSettingCommand { get; }
        public ReactiveCommand<CultureInfo, RxVoid> ChangeLanguageCommand { get; }

        /// <summary>硬件连接状态指示灯（底部状态栏）</summary>
        public HardwareStatusViewModel HardwareStatus { get; }

        // 最左侧服务器连接指示灯：颜色 + 悬停提示（离线红/连接中黄/在线绿/禁用灰）。
        // 数据源为 IServerGateway.ObserveState()，回调在非 UI 线程触发，统一 ExecuteOnUIThread 回主线程写属性。
        private MediaBrush _serverStateBrush = MediaBrushes.Gray;
        /// <summary>服务器连接指示灯颜色（默认禁用灰，供状态栏注入）</summary>
        public MediaBrush ServerStateBrush
        {
            get => _serverStateBrush;
            private set => ExecuteOnUIThread(() => this.RaiseAndSetIfChanged(ref _serverStateBrush, value));
        }

        private string _serverStateToolTip = string.Empty;
        /// <summary>服务器连接指示灯悬停提示文案</summary>
        public string ServerStateToolTip
        {
            get => _serverStateToolTip;
            private set => ExecuteOnUIThread(() => this.RaiseAndSetIfChanged(ref _serverStateToolTip, value));
        }

        /// <summary>把网关状态翻译为指示灯颜色与提示（属性 setter 自带回 UI 线程调度，可安全从后台线程调用）。</summary>
        private void ApplyServerState(ServerConnectionState state)
        {
            switch (state)
            {
                case ServerConnectionState.Online:
                    ServerStateBrush = MediaBrushes.LimeGreen;
                    ServerStateToolTip = LanguageManager.Instance["SIP_ServerOnline"];
                    break;
                case ServerConnectionState.Connecting:
                    ServerStateBrush = MediaBrushes.Orange;
                    ServerStateToolTip = LanguageManager.Instance["SIP_ServerConnecting"];
                    break;
                case ServerConnectionState.Disabled:
                    ServerStateBrush = MediaBrushes.Gray;
                    ServerStateToolTip = LanguageManager.Instance["SIP_ServerDisabled"];
                    break;
                default: // Offline
                    ServerStateBrush = MediaBrushes.Red;
                    ServerStateToolTip = LanguageManager.Instance["SIP_ServerOffline"];
                    break;
            }
        }

        // 状态栏时钟：每秒刷新（运行时长与当前日期时间）。运行起点在 AppRuntime（单一事实源），
        // 版本与更新页读同一个值，两处文案才可能逐字符一致。
        private readonly DispatcherTimer _clockTimer;

        private string _appRuntimeText = string.Empty;
        /// <summary>软件运行时长（按量级自动格式化：天+小时/时+分/分+秒/秒）</summary>
        public string AppRuntimeText
        {
            get => _appRuntimeText;
            private set => this.RaiseAndSetIfChanged(ref _appRuntimeText, value);
        }

        private string _currentDateTimeText = string.Empty;
        /// <summary>当前日期时间（yyyy-MM-dd HH:mm:ss）</summary>
        public string CurrentDateTimeText
        {
            get => _currentDateTimeText;
            private set => this.RaiseAndSetIfChanged(ref _currentDateTimeText, value);
        }

        private bool _logoutCountdownVisible;
        /// <summary>当前账户自动退出倒计时是否可见（无倒计时=false，状态栏据此隐藏整块）</summary>
        public bool LogoutCountdownVisible
        {
            get => _logoutCountdownVisible;
            private set => this.RaiseAndSetIfChanged(ref _logoutCountdownVisible, value);
        }

        private string _logoutCountdownText = string.Empty;
        /// <summary>当前账户自动退出倒计时文本（mm:ss 或 ss）；不可见时为空</summary>
        public string LogoutCountdownText
        {
            get => _logoutCountdownText;
            private set => this.RaiseAndSetIfChanged(ref _logoutCountdownText, value);
        }

        // 系统日志操作权限（响应式，随登录状态自动更新）
        private readonly ObservableAsPropertyHelper<bool> _canClearLogs;
        /// <summary>清除日志按钮可用性</summary>
        public bool CanClearLogs => _canClearLogs.Value;

        public MainViewModel(IAppLogger logger, IConfigManager configManager, HardwareStatusViewModel hardwareStatus, HomeView homeView, LoginViewModel loginViewModel, SysSharedResources sysSharedResources, IPermissionService permissionService, INavigationService navigationService, INotificationService notification, ITestModuleRegistry? moduleRegistry = null, IServerGateway? serverGateway = null, ILoginService? loginService = null)
        {
            // 获取依赖注入的日志管理器
            _logger = logger;
            _permissionService = permissionService;
            _navigation = navigationService;
            _notification = notification;
            _moduleRegistry = moduleRegistry;
            // 单次密钥临时会话的到期倒计时由 LoginService 持有（与登录页同一单例），状态栏倒计时区复用
            _loginService = loginService;
            // 菜单导航表 = 宿主页 + 模块贡献页合并（模块页 DI 已在各自 RegisterServices 登记）
            _menuPageTypes = BuildMergedMenuPageTypes(moduleRegistry);
            HardwareStatus = hardwareStatus;
            _logger.LogEntryAdded += OnLogEntryAdded;
            _logger.LogEntryCleared += OnLogEntryCleared;
            foreach (var item in _logger.GetLogEntries())
                Logs.Add(item);

            // 阶段 1（性能优化 A3）：启动日志 100ms 攢窗刷新定时器。MainViewModel 为应用内单例，
            // 与 Application 同生命期；DispatcherTimer 随 Dispatcher 退出自然停，无需显式 Dispose。
            _logFlushTimer.Tick += (_, _) => FlushPendingLogs();
            _logFlushTimer.Start();

            _configManager = configManager;
            try
            {
                _loginViewModel = loginViewModel;
                _sysSharedResources = sysSharedResources;
                _sysSharedResources.LoginUserChanged += SysSharedResources_LoginUserChanged;
                if (_sysSharedResources.NowLoginUser != null)
                {
                    SysSharedResources_LoginUserChanged(_sysSharedResources.NowLoginUser, LoginChangedType.LogIn);
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"{LanguageManager.Instance["MW_ObtainingSharedResourcesError"]}{ex.Message}", ex, category: LogCategory.System);
            }

            LanguageManager.Instance.PropertyChanged += Language_PropertyChanged;

            // 创建当前视图的默认值：未登录时显示登录提示视图，已登录时显示首页
            object initialView = IsLoggedIn ? homeView : new LoginPromptView();
            // 初始化CurrentView属性
            _currentView = _currentViewSubject
                .StartWith(initialView)
                .ToProperty(this, x => x.CurrentView);

            // 系统日志操作权限（响应式，随登录状态自动更新）
            _canClearLogs = _permissionService.ObservePermission(PermissionType.ClearSystemLog)
                .ToProperty(this, x => x.CanClearLogs);

            // 服务器连接指示灯：订阅网关状态流（BehaviorSubject 含初始值，故订阅即刷新一次）。
            // 网关未注册（null）时保持禁用灰。
            if (serverGateway is not null)
            {
                serverGateway.ObserveState()
                    .Subscribe(state => ApplyServerState(state));
            }
            else
            {
                ApplyServerState(ServerConnectionState.Disabled);
            }

            // 创建ReactiveCommand（权限检查融入 canExecute，BindCommand 自动将 CanExecute 映射到按钮 IsEnabled）
            SelectCmd = ReactiveCommand.Create<string, RxVoid>(ExecuteSelectCmd);
            ClearLogsCommand = ReactiveCommand.Create(
                () => ExecuteClearLogs(RxVoid.Default),
                this.WhenAnyValue(x => x.CanClearLogs));
            OpenLogDirectoryCommand = ReactiveCommand.Create(() => ExecuteOpenLogDirectory(RxVoid.Default));
            OpenHistoryLogCommand = ReactiveCommand.Create(() => ExecuteOpenHistoryLog(RxVoid.Default));
            LoginCommand = ReactiveCommand.Create(() => ExecuteLogin(RxVoid.Default));
            LogoutCommand = ReactiveCommand.Create(() => ExecuteLogout(RxVoid.Default));
            LogswitchCommand = ReactiveCommand.Create(() => ExecuteLogswitch(RxVoid.Default));
            ShowUserLoginSettingCommand = ReactiveCommand.Create(() => ExecuteShowUserLoginSetting(RxVoid.Default));
            ChangeLanguageCommand = ReactiveCommand.Create<CultureInfo, RxVoid>(ExecuteChangeLanguage);

            // 初始视图为登录提示视图时注入登录命令（视图先于命令创建）
            if (initialView is LoginPromptView initialLoginPromptView)
            {
                initialLoginPromptView.LoginCommand = LoginCommand;
            }

            // 监听SelectCmd执行
            SelectCmd.Subscribe();

            // 登录状态/页面权限推送：重建侧栏菜单；注销时立即卸载页面为登录提示视图；
            // 当前页面在新菜单中不可见（角色权限变更）时回退首页（此处用户已就绪，权限判定以 PermissionService 为准）
            _permissionService.ObserveCurrentUser().Subscribe(user =>
            {
                BuildMenuGroups();

                if (user is null)
                {
                    ShowLoginPromptView();
                }
                else if (!IsMenuItemVisible(nowPageName))
                {
                    ExecuteSelectCmd("HomeMenuItem");
                }
            });

            // 状态栏时钟：每秒刷新运行时长与当前时间
            RefreshClockTexts();
            _clockTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            _clockTimer.Tick += (_, _) => RefreshClockTexts();
            _clockTimer.Start();
        }

        /// <summary>刷新状态栏时钟文本（运行时长 + 当前日期时间）</summary>
        private void RefreshClockTexts()
        {
            // 格式化口径与键都在 AppRuntime 内实现，这里只负责抬属性
            AppRuntimeText = AppRuntime.FormatElapsed(DateTime.Now - AppRuntime.StartedAt);

            CurrentDateTimeText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");

            RefreshLogoutCountdown();
        }

        /// <summary>刷新当前账户退出倒计时（与状态栏时钟同频每秒一次；无倒计时则隐藏）。</summary>
        private void RefreshLogoutCountdown()
        {
            // 两个来源互斥：单次密钥临时会话走 LoginService（到期自动注销，不占用自动退出计时器），
            // 普通账户走 SysSharedResources 的自动退出倒计时；优先取临时会话剩余。
            TimeSpan? tempRemaining = _loginService is { IsTemporarySession: true } ? _loginService.TemporaryRemaining : null;
            int? quitSeconds = _sysSharedResources?.QuitCountdownSeconds;
            TimeSpan? remaining = tempRemaining is TimeSpan tr && tr > TimeSpan.Zero
                ? tr
                : quitSeconds is int qs && qs > 0 ? TimeSpan.FromSeconds(qs) : null;

            if (remaining is TimeSpan r && r > TimeSpan.Zero)
            {
                LogoutCountdownText = r.TotalMinutes >= 1
                    ? $"{(int)r.TotalMinutes:00}:{r.Seconds:00}"
                    : $"{r.Seconds:00}";
                LogoutCountdownVisible = true;
            }
            else
            {
                LogoutCountdownVisible = false;
                LogoutCountdownText = string.Empty;
            }
        }

        private void OnLogEntryCleared(object? sender, EventArgs e)
        {
            // 阶段 1 A3：清空时一并把攢窗队列里的候选丢弃，避免定时器晚一步把旧日志追回来。
            _logAggregator.Discard();

            void Clear()
            {
                Logs.Clear();
            }
            if (System.Windows.Application.Current.Dispatcher.CheckAccess()) Clear();
            else System.Windows.Application.Current.Dispatcher.BeginInvoke(Clear);
        }

        private void OnLogEntryAdded(object? sender, LogEntry entry)
        {
            // 阶段 1 A3：统一入攢窗队列；Error/Fatal 直接射 UI 线程 flush，其余交给 100ms DispatcherTimer。
            bool urgent = _logAggregator.Enqueue(entry);
            if (!urgent)
            {
                return;
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null) return;
            if (dispatcher.CheckAccess())
            {
                FlushPendingLogs();
            }
            else
            {
                dispatcher.BeginInvoke(FlushPendingLogs);
            }
        }

        /// <summary>
        /// 排空攢窗队列，一次 AddRange 到 Logs；超限时一次 RemoveRange。
        /// 仅在 UI 线程执行（由 DispatcherTimer.Tick 或 BeginInvoke 保证）。
        /// </summary>
        private void FlushPendingLogs()
        {
            if (_logAggregator.IsEmpty)
            {
                return;
            }

            List<LogEntry> batch = _logAggregator.Drain();
            if (batch.Count == 0)
            {
                return;
            }

            Logs.AddRange(batch);

            int max = _logger.MaxLogEntries;
            if (max > 0)
            {
                int excess = Logs.Count - max;
                if (excess > 0)
                {
                    Logs.RemoveRange(0, excess);
                }
            }
        }

        private void Language_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            var cultureInfo = LanguageManager.CurrentCulture;
            _logger.Info($"{LanguageManager.Instance["MW_LanguageSwitchedToText"]}: {cultureInfo.DisplayName}({cultureInfo.Name})", "System", category: LogCategory.System);
            // 语言切换后立即刷新运行时长文本（单位词随语言变化）
            RefreshClockTexts();
            // 语言切换后重建菜单（刷新本地化标题，保留展开与选中状态）
            BuildMenuGroups();
            // 切换语言时特定页面不刷新
            switch (nowPageName)
            {
                case "SoftwareSettingMenuItem":
                    isRefreshPage = false;
                    break;
                default:
                    break;
            }
        }

        /// <summary>
        /// 登录状态变更事件入口。<b>必须编组到 UI 线程</b>：<see cref="SysSharedResources.LoginUserChanged"/>
        /// 是在触发者所在线程上同步调用的普通事件，而本处理器最终会 ExecuteSelectCmd → ResolveView 直接 new 出
        /// WPF 可视对象（连它自己的失败兜底页 ErrorView 也是可视对象），在非 UI 线程上必然抛
        /// 「调用线程无法访问此对象 / 调用线程必须为 STA」。真实存在的三个后台线程触发源：
        /// 单次密钥与扫码登录（LoginService 内 ConfigureAwait(false) 后的续接）、临时会话到期自动注销、
        /// SysSharedResources 自动退出计时器（System.Timers.Timer）。
        /// 本类其余状态属性 setter 早已逐条走 ExecuteOnUIThread，这里只是把同一约定补到导航上——
        /// 这也正是「状态栏显示登录成功、主页却还是未登录页」这种半截现象的由来。
        /// CheckAccess 已在 UI 线程时原样内联（用户名密码/切换登录沿用同步语义，行为与改动前一致）。
        /// </summary>
        private void SysSharedResources_LoginUserChanged(SysUserDto? sysUserDto, LoginChangedType changedType)
        {
            _ = ExecuteOnUIThreadAsync(() => ApplyLoginUserChanged(sysUserDto, changedType));
        }

        private void ApplyLoginUserChanged(SysUserDto? sysUserDto, LoginChangedType changedType)
        {
            try
            {
                switch (changedType)
                {
                    case LoginChangedType.None:
                        break;
                    case LoginChangedType.LogIn:
                        // 登录操作
                        _logger.Info($"{LanguageManager.Instance["MW_UserText_1"]}{LanguageManager.Instance["SY_CommonDelimiter"]}[{sysUserDto?.ShowUserName}]{LanguageManager.Instance["SY_CommonDelimiter"]}{LanguageManager.Instance["MW_LoginText_1"]}", "System", category: LogCategory.Security);
                        // 启动阶段（闪屏在屏）不弹“欢迎回来”：那时这条提示要么被 Topmost 闪屏盖住、
                        // 要么贴着它一起淡出，等于白弹。启动时的自动登录不是用户动作，日志照记；
                        // 之后的手动登录/注销时启动早已收尾，照旧弹。
                        if (App.IsStartupComplete)
                        {
                            _notification.Success($"[{sysUserDto?.ShowUserName}]{LanguageManager.Instance["SY_Comma"]}{LanguageManager.Instance["SY_CommonDelimiter"]}{LanguageManager.Instance["MW_LoginText_2"]}");
                        }
                        break;
                    case LoginChangedType.LogOut:
                        // 注销操作
                        IsLoggedIn = false;
                        CurrentUserName = string.Empty;
                        CurrentUserRole = string.Empty;
                        IsCustomAvatarAvailable = false;
                        CustomAvatarPath = string.Empty;
                        _logger.Info($"{LanguageManager.Instance["MW_UserText_1"]}{LanguageManager.Instance["SY_CommonDelimiter"]}[{lastUserName}]{LanguageManager.Instance["SY_CommonDelimiter"]}{LanguageManager.Instance["MW_LogoutText_1"]}", "System", category: LogCategory.Security);
                        _notification.Success($"[{lastUserName}]{LanguageManager.Instance["SY_Comma"]}{LanguageManager.Instance["SY_CommonDelimiter"]}{LanguageManager.Instance["MW_LogoutText_1"]}{LanguageManager.Instance["SY_CommonDelimiter"]}{LanguageManager.Instance["SY_SuccessText"]}{LanguageManager.Instance["SY_ExclamationMark"]}");
                        break;
                    case LoginChangedType.LogSwitch:
                        // 切换用户操作
                        _logger.Info($"{LanguageManager.Instance["MW_SwitchUser"]}{LanguageManager.Instance["SY_CommonDelimiter"]}{LanguageManager.Instance["SY_ToText"]}[{sysUserDto?.ShowUserName}]", "System", category: LogCategory.Security);
                        _notification.Success($"[{sysUserDto?.ShowUserName}]{LanguageManager.Instance["SY_Comma"]}{LanguageManager.Instance["MW_LoginText_2"]}");
                        break;
                    default:
                        break;
                }
                lastUserName = sysUserDto?.ShowUserName ?? string.Empty;
                if (sysUserDto is not null)
                {
                    // 已登录状态
                    IsLoggedIn = true;
                    CurrentUserName = sysUserDto.ShowUserName;
                    CurrentUserRole = sysUserDto.ShowRoleName;
                    CustomAvatarPath = sysUserDto.Gavatar.ToString();

                    // 检查Avatar路径是否可用
                    if (!string.IsNullOrEmpty(sysUserDto.Avatar))
                    {
                        string avatarPath = sysUserDto.Avatar;
                        if (StringUtils.UrlChecked(avatarPath))
                        {
                            CustomAvatarPath = avatarPath;
                            IsCustomAvatarAvailable = true;
                        }
                        else
                        {
                            IsCustomAvatarAvailable = false;
                            _logger.Error($"{LanguageManager.Instance["MW_AvatarErrorText_1"]}{LanguageManager.Instance["SY_Colon"]} " + avatarPath, category: LogCategory.Security);
                        }
                    }
                    else
                    {
                        IsCustomAvatarAvailable = false;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"{LanguageManager.Instance["MW_SwitchLoginErrorText_1"]}{LanguageManager.Instance["SY_Colon"]}" + ex.Message, ex, category: LogCategory.Security);
                // 发生错误时，重置为未登录状态
                IsLoggedIn = false;
                CurrentUserName = string.Empty;
                CurrentUserRole = string.Empty;
                IsCustomAvatarAvailable = false;
                CustomAvatarPath = string.Empty;
                _notification.Warning($"{LanguageManager.Instance["MW_SwitchLoginErrorText_1"]}");
            }
            finally
            {
                // 登录重新刷新页面
                if (isRefreshPage)
                {
                    ExecuteSelectCmd(nowPageName);
                }
                else
                {
                    isRefreshPage = true;
                }
            }
        }

        private RxVoid ExecuteSelectCmd(object parameter)
        {
            if (parameter is string menuHeader)
            {
                // 未登录守卫：任何导航请求统一显示登录提示视图（防御非菜单导航路径）
                if (_permissionService is null || !_permissionService.IsLoggedIn)
                {
                    ShowLoginPromptView();
                    return RxVoid.Default;
                }

                nowPageName = menuHeader;
                try
                {
                    object? newView = null;

                    // 软件设置页页面级权限检查
                    if (menuHeader == "SoftwareSettingMenuItem"
                        && _permissionService is not null
                        && !_permissionService.HasPermission(PermissionType.EditSoftwareSetting))
                    {
                        _notification.Warning(LanguageManager.Instance["MW_NoPermissionText"]);
                        return RxVoid.Default;
                    }

                    // 视图类型只从合并导航表取（宿主页 + 模块贡献页；与文案索引同一张表）；未知导航键仍回首页，与旧 switch 的默认分支一致
                    Type viewType = _menuPageTypes.TryGetValue(menuHeader, out Type? mappedViewType)
                        ? mappedViewType
                        : typeof(HomeView);
                    newView = _navigation.ResolveView(viewType);

                    // 使用Subject更新CurrentView
                    _currentViewSubject.OnNext(newView ?? new object());

                    // 导航只落 Debug：菜单点击很频繁，Information 会被页面切换刷屏；
                    // 但它属于用户操作，分类固定 UserAction，查“谁点到了哪里”时按分类过滤即可
                    _logger.Debug($"打开页面：{menuHeader}", "System", category: LogCategory.UserAction);
                }
                catch (Exception ex)
                {
                    // 记录错误日志
                    _logger.Error($"{LanguageManager.Instance["SY_LoadText"]}{LanguageManager.Instance["SY_PageText"]}[{menuHeader}]{LanguageManager.Instance["SY_FailedText"]}{LanguageManager.Instance["SY_Colon"]} {ex.Message}", ex, "System", category: LogCategory.UserAction);

                    // 显示错误页：把本壳的导航能力以回调直接传入（ErrorViewModel 不再反查全局容器取 MainViewModel）
                    var errorViewModel = new ErrorView(ex, menuHeader, pageKey => SelectCmd.Execute(pageKey).Subscribe());
                    _currentViewSubject.OnNext(errorViewModel);
                }

                // 同步菜单选中态（目标 Key 不在菜单中时清除全部选中）
                SyncMenuSelection();

                // 从搜索命中项进入本页时，顺带请求一次页内文本定位（无关键词时为空操作）
                RequestLocateCurrentSearch();

                return RxVoid.Default;
            }

            return RxVoid.Default;
        }

        /// <summary>
        /// 把当前搜索关键词作为定位请求发出。无处理器（宿主未订阅）、无命中、页面还未 ready 都不影响导航本身，
        /// 因此整段静默处理：定位是锦上添花，不该因为一个文本没找到而给用户抛出可见错误。
        /// </summary>
        private void RequestLocateCurrentSearch()
        {
            string keyword = MenuSearchText.Trim();
            if (keyword.Length == 0)
            {
                return;
            }

            try
            {
                LocateTextRequested.Handle(keyword).Subscribe();
            }
            catch
            {
                // 见上：静默
            }
        }

        /// <summary>
        /// 重建侧栏菜单：未登录时整体清空；已登录时按页面访问权限过滤
        /// （首页/设备总览常显，其余项需对应权限），保留用户已手动切换的组展开状态并同步选中态。
        /// <para>
        /// 一级分组按「用户任务」收敛为 4 组（不再按技术归属/单项独占拆组）：
        /// 主页（当前工位）→ 调试与配置（把机器调到能跑）→ 数据与备份（看、查、清、备）→ 系统与帮助（应用自身）。
        /// 新增页面先想清楚“用户是在哪个环节用它”，再决定入哪组，不要因为“技术上都属于设置”就合并。
        /// </para>
        /// </summary>
        private void BuildMenuGroups()
        {
            // 阶段 1（性能优化 A3）：把 Clear + 6 次 AddMenuGroup + AppendModuleMenuGroups 的多轮变更
            // 打包为单次 Reset 通知，避免侧栏在登录/语言切换时逐条重排。
            MenuGroups.BatchUpdate(() =>
            {
                // 保留用户已手动切换的组展开状态
                Dictionary<string, bool> expandedStates = MenuGroups.ToDictionary(group => group.Key, group => group.IsExpanded);
                MenuGroups.Clear();

                // 未登录：菜单整体清空（菜单区不可见，用户区保留）
                if (_permissionService is null || !_permissionService.IsLoggedIn)
                {
                    return;
                }

                // 主页：当前工位状态（首页）+ 设备总览，两项常显、不挂权限。
                // 组标题用独立键 MW_HomeGroup，避免与组内「首页」项共用 MW_HomePage 而显示成「主页 / 主页」。
                AddMenuGroup("HomeGroup", "MW_HomeGroup", "\ue7c6", expandedStates,
                    ("HomeMenuItem", "MW_HomePage", "\ue867", null),
                    ("DeviceHomeMenuItem", "MW_DeviceHomePage", "\uec23", null));
                // 调试与配置：现场把机器调到能跑——选配方 → 调设备 → 配硬件 → 配连接。
                // 「硬件设置/连接设置」从原「设置」组上移：它们是设备与产线的参数，不是应用自身的偏好。
                AddMenuGroup("DebugConfigGroup", "MW_DebugConfig", "\ue650", expandedStates,
                    ("ArchiveSettingMenuItem", "MW_ArchiveSetting", "\ue69a", PermissionType.ViewArchiveSetting),
                    ("DeviceDebugMenuItem", "MW_DeviceDebug", "\ueb61", PermissionType.ViewDeviceDebug),
                    ("HardwareSettingMenuItem", "MW_HardwareSetting", "\uec8c", PermissionType.ViewHardwareSetting),
                    ("ConnectionSettingMenuItem", "MW_ConnectionSetting", "\ue678", PermissionType.ViewConnectionSetting),
                    // 外部接口：MES/MES 中转/IoT/数采的端点配置、模块绑定与诊断（与连接设置同权限）
                    ("ExternalIntegrationMenuItem", "MW_ExternalIntegration", "\ue774", PermissionType.ViewConnectionSetting));
                // 数据与备份：看数据 → 查明细 → 清数据 → 备份归档。
                // 「数据管理」从原「设置」组移入：它是清理/备份动作，不是配置项。
                AddMenuGroup("DataBackupGroup", "MW_DataBackup", "\ue64c", expandedStates,
                    ("DataStatisticsMenuItem", "MW_DataStatistics", "\ue677", PermissionType.ViewDataStatistics),
                    ("RecordQueryMenuItem", "MW_RecordQuery", "\uec4c", PermissionType.ViewRecordQuery),
                    ("DataManagementMenuItem", "MW_DataManagement", "\ue653", PermissionType.ViewDataManagement),
                    ("BackupMenuItem", "MW_BackupSetting", "\ue89b", PermissionType.ViewBackupSetting));
                // 系统与帮助：只放应用自身相关——偏好、文档、关于（含授权信息 + 检查更新）。
                AddMenuGroup("SystemHelpGroup", "MW_SystemHelp", "\ueb8d", expandedStates,
                    ("SoftwareSettingMenuItem", "MW_SoftwareSetting", "\ueb63", PermissionType.ViewSoftwareSetting),
                    // ST-14 文档页：图标用 \ueb91（文档），与页内“查看/打开目录”按钮同一图形口径
                    ("DocumentsMenuItem", "MW_Documents", "\ueb91", PermissionType.ViewDocuments),
                    // ST-12 关于页：应用信息 + 授权信息 + 检查更新（图标 \ued1e 与「帮助」语义一致）
                    ("VersionUpdateMenuItem", "MW_About", "\ued1e", PermissionType.ViewAbout)
#if DEBUG
                    // UI 组合组件样例页：仅调试构建可见（无权限要求）
                    , ("UiComponentSampleMenuItem", "MW_UiComponentSample", "\ue650", null)
#endif
                    );

                AppendModuleMenuGroups(expandedStates);

                SyncMenuSelection();
            });
        }

        /// <summary>
        /// 把各测试模块贡献的自有页面聚合进侧栏：按 MenuGroupKey 分组、组内按 Order 排序，
        /// 插入「调试与配置」组之后（模块设备调试类页的传统位置）；无模块注册表/无贡献页时零插入。
        /// </summary>
        private void AppendModuleMenuGroups(Dictionary<string, bool> expandedStates)
        {
            if (_moduleRegistry is null)
            {
                return;
            }

            // 收集全部模块页并按组聚合（同组多模块时合并进同一侧栏组）
            List<IGrouping<string, (ITestModuleDescriptor Module, ModulePageDescriptor Page)>> pageGroups =
            [
                .. _moduleRegistry.Modules
                    .SelectMany(module => module.Pages.Select(page => (module, page)))
                    .GroupBy(item => item.page.MenuGroupKey)
            ];

            // 插到「调试与配置」组之后（组不存在时自然回退为追加末尾），保持既有视觉次序
            int insertAt = Math.Min(MenuGroups.TakeWhile(group => group.Key != "DebugConfigGroup").Count() + 1, MenuGroups.Count);

            int offset = 0;
            foreach (var group in pageGroups)
            {
                var items = group
                    .OrderBy(item => item.Page.Order)
                    .Select(item => ($"{ModulePageKeyPrefix}{item.Module.ModuleId}:{item.Page.MenuGroupKey}",
                        item.Page.MenuHeaderResKey, item.Page.Icon, item.Page.Permission))
                    .ToArray();

                // 组标题/图标取组内首个页的声明（同组共享一个侧栏分组头）
                (string _, string headerResKey, string icon, PermissionType? _) = items[0];
                SideMenuGroupModel menuGroup = BuildMenuGroup(group.Key, headerResKey, icon, expandedStates, items);
                if (menuGroup.Items.Count > 0)
                {
                    MenuGroups.Insert(insertAt + offset, menuGroup);
                    offset++;
                }
            }
        }

        /// <summary>构建单个菜单组：逐项做页面访问权限过滤（Permission 为 null 的项常显），组内全部项被剔除时整组隐藏</summary>
        private void AddMenuGroup(string groupKey, string groupResKey, string groupIcon,
            Dictionary<string, bool> expandedStates,
            params (string Key, string ResKey, string Icon, PermissionType? Permission)[] items)
        {
            SideMenuGroupModel group = BuildMenuGroup(groupKey, groupResKey, groupIcon, expandedStates, items);

            if (group.Items.Count > 0)
            {
                MenuGroups.Add(group);
            }
        }

        /// <summary>组装单个菜单组（含权限过滤）；由 AddMenuGroup 与模块页组共用</summary>
        private SideMenuGroupModel BuildMenuGroup(string groupKey, string groupResKey, string groupIcon,
            Dictionary<string, bool> expandedStates,
            (string Key, string ResKey, string Icon, PermissionType? Permission)[] items)
        {
            SideMenuGroupModel group = new()
            {
                Key = groupKey,
                Header = LanguageManager.Instance[groupResKey],
                Icon = groupIcon,
                IsExpanded = !expandedStates.TryGetValue(groupKey, out bool isExpanded) || isExpanded,
            };

            foreach ((string key, string resKey, string icon, PermissionType? permission) in items)
            {
                if (permission is PermissionType requiredPermission
                    && _permissionService is not null
                    && !_permissionService.HasPermission(requiredPermission))
                {
                    continue;
                }

                group.Items.Add(new SideMenuNodeModel
                {
                    Key = key,
                    Header = LanguageManager.Instance[resKey],
                    Icon = icon,
                    // 页面正文搜索的数据源；索引未建时为空集合（只按标题匹配），建完由 EnsurePageTextIndex 补挂
                    PageTextKeys = PageTextKeysOf(key),
                });
            }

            return group;
        }

        /// <summary>
        /// 同步菜单选中态：目标 Key 存在于菜单中则仅选中该项；
        /// 目标 Key 不在菜单中（如用户登录设置页、登录提示视图）则清除全部选中。
        /// </summary>
        private void SyncMenuSelection()
        {
            foreach (SideMenuGroupModel group in MenuGroups)
            {
                foreach (SideMenuNodeModel item in group.Items)
                {
                    item.IsSelected = item.Key == nowPageName;
                }
            }
        }

        /// <summary>判断导航键对应的菜单项在当前菜单中是否可见</summary>
        private bool IsMenuItemVisible(string menuKey)
        {
            foreach (SideMenuGroupModel group in MenuGroups)
            {
                foreach (SideMenuNodeModel item in group.Items)
                {
                    if (item.Key == menuKey)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>显示登录提示视图（幂等：当前已是登录提示视图时跳过）</summary>
        private void ShowLoginPromptView()
        {
            if (CurrentView is not LoginPromptView)
            {
                _currentViewSubject.OnNext(CreateLoginPromptView());
            }
        }

        /// <summary>创建登录提示视图并注入登录命令</summary>
        private LoginPromptView CreateLoginPromptView()
        {
            return new LoginPromptView { LoginCommand = LoginCommand };
        }

        private RxVoid ExecuteClearLogs(RxVoid parameter)
        {
            _logger.ClearLogs();
            return RxVoid.Default;
        }

        private RxVoid ExecuteOpenLogDirectory(RxVoid parameter)
        {
            try
            {
                // 获取日志目录路径（统一收敛到 {app}\Data\Logs）
                string logDir = AppPathPlaceholder.DefaultLogsDirectory;

                // 检查目录是否存在
                if (Directory.Exists(logDir))
                {
                    Process.Start(new ProcessStartInfo(logDir) { UseShellExecute = true });
                    _logger.Info(LanguageManager.Instance["MW_LogDirectoryOpenedText"], "System", category: LogCategory.UserAction);
                }
                else
                {
                    // 目录不存在，显示警告
                    _logger.Warn(LanguageManager.Instance["MW_LogDirectoryNotExistText"], "System", category: LogCategory.UserAction);
                    _notification.WarningGlobal(LanguageManager.Instance["MW_LogDirectoryNotExistCheckApplicationLogText"]);
                }
            }
            catch (Exception ex)
            {
                // 处理打开目录时的异常
                _logger.Error($"{LanguageManager.Instance["MW_OpenLogDirectoryFailedText"]}: {ex.Message}", "System", category: LogCategory.UserAction);
                _notification.WarningGlobal($"{LanguageManager.Instance["MW_OpenLogDirectoryFailedText"]}: {ex.Message}");
            }

            return RxVoid.Default;
        }

        private RxVoid ExecuteOpenHistoryLog(RxVoid parameter)
        {
            // 窗口自身的取数/异常由启动器与 ViewModel 负责，这里只给一条「谁在什么时候看了历史日志」的操作痕迹
            HistoryLogLauncher.Show();
            _logger.Info("打开历史日志查询窗口", "SystemLog", category: LogCategory.UserAction);
            return RxVoid.Default;
        }

        private RxVoid ExecuteLogin(RxVoid parameter)
        {
            try
            {
                var loginView = _navigation.ResolveView<LoginView>();
                if (loginView != null)
                {
                    // 以模态对话框形式显示登录窗口
                    loginView.ShowDialog();
                }
                else
                {
                    _logger.Error(LanguageManager.Instance["MW_CannotGetLogswitchViewInstanceText"], "System", category: LogCategory.Security);
                    _notification.Warning($"{LanguageManager.Instance["MW_OpenSwitchUserLoginPageFailedContactAdminText"]}");
                }
            }
            catch (Exception ex)
            {
                _logger.Error($"{LanguageManager.Instance["MW_SwitchUserErrorOccurredText"]}: {ex.Message}", "System", category: LogCategory.Security);
                _notification.Error($"{LanguageManager.Instance["MW_SwitchUserErrorOccurredText"]}: {ex.Message}");
            }

            return RxVoid.Default;
        }

        private RxVoid ExecuteLogout(RxVoid parameter)
        {
            try
            {
                MessageBoxResult messageBoxResult = AppFramework.UI.Controls.AntMessageBox.Show(LanguageManager.Instance["MW_ConfirmLogoutText"], LanguageManager.Instance["MW_PromptText"], MessageBoxButton.OKCancel, MessageBoxImage.Question);
                if (messageBoxResult == MessageBoxResult.OK && _sysSharedResources != null)
                {
                    SysUserDto? sysUserDto = _sysSharedResources.NowLoginUser;
                    _sysSharedResources.NowLoginUser = null;
                }
            }
            catch (Exception ex)
            {
                _logger.Error(LanguageManager.Instance["MW_LogoutUserExceptionText"], "System", category: LogCategory.Security);
                _notification.Error($"{LanguageManager.Instance["MW_LogoutErrorOccurredText"]}: {ex.Message}");
            }
            return RxVoid.Default;
        }

        private RxVoid ExecuteLogswitch(RxVoid parameter)
        {
            try
            {
                var loginView = _navigation.ResolveView<LogswitchView>();
                if (loginView != null)
                {
                    // 以模态对话框形式显示登录窗口
                    loginView.ShowDialog();
                }
                else
                {
                    _logger.Error(LanguageManager.Instance["MW_CannotGetLogswitchViewInstanceText"], "System", category: LogCategory.Security);
                    _notification.Warning(LanguageManager.Instance["MW_OpenSwitchUserLoginPageFailedContactAdminText"]);
                }
            }
            catch (Exception ex)
            {
                _logger.Error(LanguageManager.Instance["MW_SwitchUserExceptionText"], "System", category: LogCategory.Security);
                _notification.Error($"{LanguageManager.Instance["MW_SwitchUserErrorOccurredText"]}: {ex.Message}");
            }
            return RxVoid.Default;
        }

        private RxVoid ExecuteShowUserLoginSetting(RxVoid parameter)
        {
            ExecuteSelectCmd("LoginSetting");
            return RxVoid.Default;
        }

        /// <summary>
        /// 执行语言切换
        /// </summary>
        /// <param name="cultureInfo">目标语言文化信息</param>
        private RxVoid ExecuteChangeLanguage(CultureInfo cultureInfo)
        {
            if (cultureInfo != null)
            {
                try
                {
                    // 保存当前设置语言
                    SoftwareSettings softwareSettings = _configManager.Get<SoftwareSettings>() ?? new SoftwareSettings();
                    if (!softwareSettings.Culture.Equals(cultureInfo))
                    {
                        softwareSettings.Culture = cultureInfo;
                        _configManager.Set(softwareSettings);

                        // 使用LanguageManager切换语言
                        LanguageManager.Instance.ChangeLanguage(cultureInfo);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error($"{LanguageManager.Instance["MW_LanguageSwitchFailedText"]}: {ex.Message}", ex, "System", category: LogCategory.System);
                    _notification.Warning($"{LanguageManager.Instance["MW_LanguageSwitchFailedText"]}: {ex.Message}");
                }
            }
            return RxVoid.Default;
        }
    }
}
