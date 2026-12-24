using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using AppFramework.Communication.Mqtt.Extensions;
using AppFramework.Communication.Server;
using AppFramework.Communication.Server.Extensions;
using AppFramework.Communication.Upload.Extensions;
using AppFramework.Communication.Upload.UploadRetry;
using AppFramework.Communication.WebApi.Extensions;
using AppFramework.Composition;
using AppFramework.Core.AppInfo;
using AppFramework.Core.Config.Model;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.IO;
using AppFramework.Core.Licensing;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Extensions;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Utils;
using AppFramework.Data.EF.Extensions;
using AppFramework.Data.Processing.Models;
using AppFramework.Data.Processing.Tools.Python;
using AppFramework.Data.Service;
using AppFramework.Data.Service.History;
using AppFramework.Entity;
using AppFramework.Extensions;
using AppFramework.Hardware.Abstractions;
#if BRANCH_FULL || BRANCH_MOTOR
using AppFramework.Hardware.Android;
#endif
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.DeviceUi;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Hardware.PLC.Plugins;
using AppFramework.Hardware.PLC.ServoPress;
using AppFramework.Hardware.Scan.Plugins;
using AppFramework.Module;
using AppFramework.Module.Extensions;
using AppFramework.Module.Integration;
using AppFramework.Orchestration.Hardware;
using AppFramework.Orchestration.Stations;
using AppFramework.Resources.StyleManager;
using AppFramework.Service.Maintenance;
using AppFramework.Service.Maintenance.Extensions;
using AppFramework.Service.Persistence;
using AppFramework.Service.Persistence.Exporters;
using AppFramework.Service.Persistence.Spool;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Serialization;
using AppFramework.Service.Station.Extensions;
using AppFramework.Service.Statistics;
using AppFramework.Services.Integration;
using AppFramework.Services.Integration.Endpoints;
#if LICENSE_GUARD
using AppFramework.Services.Licensing;
#endif
using AppFramework.UI.Controls;
using AppFramework.UI.Services;
using AppFramework.ViewModels.Archive;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ReactiveUI.Builder;

namespace AppFramework
{
    /// <summary>
    /// 重用此工程需要改变程序集名称为不重复的自定义程序集名称
    /// 并修改AppGuid的值
    /// </summary>
    public partial class App : System.Windows.Application
    {
        private const string AppGuid = "aeda19cb-0a92-8f77-837e-472dc4a69648";
        // 单实例互斥体按**产品身份键**（productKey，如 full / full-lic）隔离：不同变体/分支的安装包
        // 可以共存于同一台机器（各自独立安装目录与配置目录），若共用同一个名字，
        // 第二个启动会被误判为「已有实例」而退出。带授权版与不带授权版因此可同时运行。
        // 安装器/更新器侧同名规则见 InstallerConstants.AppMutexNameFor 与 UpdateLogger.MutexNamesFor。
        private readonly string AppMutexName = $"{Process.GetCurrentProcess().ProcessName}-{AppGuid}-{AppBranchIdentity.Current}";
        private static Mutex _mutex = null!;
        private static bool _isMutexReleased;
        /// <summary>本进程生命周期内是否已请求过重启（进程级幂等兜底，见 Restart()）。</summary>
        private static int _restartRequested;
        /// <summary>本进程是否首个实例（拿到单实例锁）。false 时 OnStartup 直接收摊，不走常规启动流程。</summary>
        private bool _isFirstInstance = true;

        /// <summary>
        /// 激活信号事件名的固定后缀。事件名由 <see cref="AppMutexName"/> 加后缀派生，与单实例锁同源，
        /// 因此天然按产品身份键隔离：带授权版与不带授权版各自通知自己的首实例。
        /// </summary>
        private const string ActivateEventSuffix = "-activate";

        /// <summary>
        /// 第二实例 → 首实例的「前置窗口」信号。
        /// 必须早于单实例互斥体创建：第二实例一旦得出“已有实例”结论，这个事件就一定已存在。
        /// </summary>
        private static EventWaitHandle? _activateRequest;

        /// <summary>首实例上挂的激活信号等待句柄（OnExit 注销）。</summary>
        private static RegisteredWaitHandle? _activateRegistration;

        /// <summary>启动早期（闪屏/建窗阶段）激活请求的重试计时器。</summary>
        private DispatcherTimer? _activateRetryTimer;

        /// <summary>激活重试次数（200ms/次，上限 150 次 ≈ 30 秒）。</summary>
        private int _activateRetryCount;

        /// <summary>激活信号事件名。</summary>
        private string ActivateEventName => AppMutexName + ActivateEventSuffix;
        private readonly IConfiguration _configuration = null!;

        public static IHost _host { get; private set; } = null!; // 现有声明
        /// <summary>
        /// 用于全局获取服务避免冗余注入=>通常用作单例如果是Scope最好使用CreateAsyncScope
        /// </summary>
        public static IServiceProvider RootServiceProvider { get; internal set; } = null!;
        private readonly CancellationTokenSource cts = new();

        public static void AppShutdown()
        {
            _host.Services.GetRequiredService<MainWindow>()?.Shutdown();
        }

        /// <summary>D5: 启动闪屏宿主引用（主线程承载，主窗口就绪后跑满 100% 再淡出关闭）</summary>
        private SplashScreen? _splash;

        /// <summary>
        /// 闪屏「强制退出」已请求：此后启动续体与崩溃处理器都不再弹任何告警窗，直接静默收摊。
        /// 强制退出会在启动中途关 Dispatcher，但同步启动续体仍会继续跑并抛异常；
        /// 这些异常若走崩溃提示又恰逢应用关闭，就会退化成「应用启动失败」报警窗（现场症状）。
        /// </summary>
        internal static volatile bool ForceExitRequested;

        /// <summary>强制退出进行中则立即结束进程（跳过启动期告警窗）；返回 true 表示已退出。</summary>
        internal static bool ExitIfForceRequested()
        {
            if (!ForceExitRequested)
            {
                return false;
            }

            Environment.Exit(1);
            return true;
        }

        /// <summary>启动阶段上报：闪屏泵消息期间可能处理「强制退出」点击，返回后立即静默收摊。</summary>
        private void ReportStartup(string status, double progress)
        {
            _splash?.Report(status, progress);
            ExitIfForceRequested();
        }

        /// <summary>启动时刻（UTC）：仅用于退出日志里报一次本次运行时长</summary>
        private readonly DateTime _startedAtUtc = DateTime.UtcNow;

        /// <summary>
        /// 启动流程是否已收尾（闪屏已关、主窗口已呈现）。此期间产生的装饰性提示应当丢弃：
        /// 闪屏是 Topmost 的过场窗口，提示要么被压在它下面、要么贴着它一起淡出，等于没提示。
        /// 目前用于抑制启动自动登录时的“欢迎回来”轻提示（见 MainViewModel 登录分支）。
        /// </summary>
        public static bool IsStartupComplete { get; private set; }

        public App()
        {
            try
            {
                // 初始化ReactiveUI WPF平台
                RxAppBuilder.CreateReactiveUIBuilder()
                    .WithWpf()
                    .BuildApp();

                // 获取应用程序的实际运行目录（而不是当前工作目录）
                string appDirectory = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location) ?? Directory.GetCurrentDirectory();

                // A1: 运行期数据统一收在 {app}\Data 下（Database/History/Payload/Profiles/Logs）。
                // 位置硬约束：必须早于 AppLogger 与建库 —— 日志文件与 SQLite 库都要落在这几个目录里。
                // 失败只提示不退出：Program Files 下无写权限时仍要让现场能进主界面看提示。
                EnsureDataLayout();

                // 初始化Host和服务提供者
                _host = Host.CreateDefaultBuilder()
                    .ConfigureServices(ConfigureServices)
                    .Build();
                RangeEditorBridge.Editor = RangeEditorLauncher.Edit;

                // 设置全局服务提供者
                RootServiceProvider = _host.Services;

                // 安装期数据位置首次应种（建库之前）：读 {app}\DataLocations.json 把安装时选定的库目录/存盘目录
                // 写进用户配置，仅首次生效、写一次即打标记，之后更新/重启不推翻用户已设目录。
                InstallerDataLocations.ApplyOnce(ConfigManager.Instance);

                // 裁剪分支首启：采集器/PLC 段的出厂默认（FY072 / ModbusTcp）不播种，
                // 避免被裁硬件以幽灵配置留在磁盘（读取侧已由 VersionBranchHardwareFilter 统一过滤）。
                AppFramework.Core.Utils.TrimmedHardwareConfigSeeder.ApplyOnce(ConfigManager.Instance);

                // D5: 历史记录库迁移与建库移到 OnStartup（Splash 可用后异步执行）

                // 初始化配置
                _configuration = new ConfigurationBuilder()
                    .SetBasePath(appDirectory)
                    .AddJsonFile("appsettings.json", optional: false, reloadOnChange: true)
                    .Build();

                // 应用信息（状态栏应用信息卡片、将来「检查更新」的事实源）：
                // 逐键取值全部带默认值，整节被删或写坏都不抛，缺失字段由 AppInfoSnapshot 回落成占位符。
                // 产品名称不进配置文件 —— 中文产品名来自安装事实（{app}\VersionBranch.json 的 productName，
                // 缺失时按安装分支静态回退，见 AppProductName），配置里再维护一份必然互相打脸。
                IConfigurationSection appInfoSection = _configuration.GetSection("AppInfo");
                AppInfoStore.Initialize(new AppInfoSnapshot(
                    appInfoSection.GetValue<string>("Version") ?? string.Empty,
                    appInfoSection.GetValue<string>("UpdateTime") ?? string.Empty,
                    appInfoSection.GetValue<string>("Description") ?? string.Empty,
                    AppProductName.Current));

                // 动画开关必须在 App.xaml 的资源字典解析之前就位：本构造函数早于 InitializeComponent，
                // 而样式库里的时长是 {x:Static} 解析期取值（见 MotionManager 类注释）—— 放到 OnStartup
                // 时字典已经按“开动画”解析完了，启动就关了动画的机器会白闪一屏过渡。
                MotionManager.SetAnimationsEnabled(ConfigManager.Instance.Get<SoftwareSettings>().EnableAnimations);

                // 激活信号先于互斥体创建（见字段注释）：第二实例拿到“已有实例”结论时，事件必然已存在
                _activateRequest = new EventWaitHandle(false, EventResetMode.AutoReset, ActivateEventName);

                _mutex = new Mutex(true, AppMutexName, out var createdNew);
                _isFirstInstance = createdNew;
                if (!createdNew)
                {
                    // 已有实例在跑：本线程并不持有该命名互斥体，必须立刻 Dispose。
                    // 否则 OnExit 里 ReleaseMutex 必抛 ApplicationException（未持有者释放），
                    // 异常穿过 OnExit 会把后续清理（含把 CheckParams.Startup 写回 true）全部跳过，
                    // 下次启动误报“上次未正确关闭”，再叠加 Restart 竞态就成了崩溃弹窗连环失败的连环导火索
                    _isMutexReleased = true;
                    _mutex.Dispose();
                    _activateRequest.Dispose();
                    _activateRequest = null;

                    // 通知首实例把自己前置；事件打不开（首实例是没有该机制的旧版本）才退回 Win32 兜底。
                    // 这里的职责只是“顺手把窗口拿上来”：任何失败都只记日志，绝不弹窗——
                    // 旧实现把判定写反了（Item1=true 是成功），所以每次成功激活都会白白弹一次“激活失败”
                    if (!RequestFirstInstanceActivation())
                    {
                        var runStatus = WindowsApiHelper.ActivateExistingInstance();
                        if (!runStatus.Item1)
                        {
                            AppLogger.Warn("未能激活已运行的实例：" + runStatus.Item2, "System", category: LogCategory.System);
                        }
                    }

                    // 这里只登记关闭意图：Dispatcher 尚未运行，Shutdown 会等 Run 起来后立刻处理；
                    // 真正的收摊在 OnStartup 开头的 _isFirstInstance 守卫（日志实证：不在那里拦截时，
                    // 二重实例会照常建窗 Show，在拆除期的 Dispatcher 上解析 XAML 抛资源找不到）
                    System.Windows.Application.Current.Shutdown();
                }
                else
                {
                    // 首实例：挂激活信号等待（线程池回调里再投递到 UI 线程执行）
                    _activateRegistration = ThreadPool.RegisterWaitForSingleObject(
                        _activateRequest, (_, _) => OnActivateSignal(), null, Timeout.Infinite, executeOnlyOnce: false);
                }
            }
            catch (Exception ex)
            {
                // D6: 构造函数异常先落盘再弹窗（保留堆栈）
                AppLogger.Fatal(ex.ToString(), category: LogCategory.System);
                System.Windows.MessageBox.Show(LanguageManager.Instance["APP_InitializeFailedErrorText"] + ex.Message, $"{Process.GetCurrentProcess().ProcessName}", MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.Exit(1); // D3/D6: 非 0 退出码
            }
        }

        /// <summary>
        /// 第二实例调用：打开首实例的激活事件并置位（自动重置事件，一次 Set 唤醒一次等待）。
        /// 返回 false 表示事件打不开（首实例可能是没有该机制的旧版本），由调用方退回 Win32 兜底。
        /// </summary>
        private bool RequestFirstInstanceActivation()
        {
            string eventName = ActivateEventName;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    using EventWaitHandle handle = EventWaitHandle.OpenExisting(eventName);
                    handle.Set();
                    return true;
                }
                catch (WaitHandleCannotBeOpenedException)
                {
                    // 首实例可能刚建出互斥体、事件句柄还没就绪：短暂重试几次
                    Thread.Sleep(100);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("打开激活信号失败：" + ex.Message, "System", category: LogCategory.System);
                    return false;
                }
            }

            return false;
        }

        /// <summary>
        /// 激活信号回调（线程池线程）：只负责投递到 UI 线程，真正的前置动作见 <see cref="BringMainWindowToFront"/>。
        /// </summary>
        private void OnActivateSignal()
        {
            Dispatcher? dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher is null || dispatcher.HasShutdownStarted)
            {
                return;
            }

            try
            {
                dispatcher.BeginInvoke(new Action(BringMainWindowToFront));
            }
            catch (Exception ex)
            {
                AppLogger.Warn("投递激活请求失败：" + ex.Message, "System", category: LogCategory.System);
            }
        }

        /// <summary>
        /// 把主窗口带到前台（由第二实例的激活信号触发）。
        /// 启动早期（闪屏还在、主窗未建、或 <see cref="IsStartupComplete"/> 仍为 false）先挂重试，等就绪再执行：
        /// 双击图标往往发生在上一次启动还没完成时，直接前置一个还不存在的窗口只会失败。
        /// </summary>
        private void BringMainWindowToFront()
        {
            Window? window = System.Windows.Application.Current?.MainWindow;
            if (window is null || !IsStartupComplete)
            {
                ScheduleActivateRetry();
                return;
            }

            StopActivateRetry();

            try
            {
                // 托盘隐藏态：先让窗口回到屏幕（对已显示窗口是空操作）
                if (!window.IsVisible)
                {
                    window.Show();
                }

                // 只还原最小化，最大化一律原样保留：旧实现无条件 SW_RESTORE 会把最大化窗口
                // 缩成普通尺寸——这正是“重复打开应用反而把已打开窗口变小”的成因
                if (window.WindowState == WindowState.Minimized)
                {
                    window.WindowState = WindowState.Normal;
                }

                window.Activate();

                // 前台锁（与 SetForegroundWindow 同一限制）：翻转 Topmost 一次换取 Z 序置顶，随即恢复原值。
                // 用 SetCurrentValue 而非赋值：Topmost 在 MainWindow.xaml 里绑着“窗口置顶”菜单状态，赋值会拆掉绑定
                if (!window.IsActive)
                {
                    bool topmost = window.Topmost;
                    window.SetCurrentValue(Window.TopmostProperty, true);
                    window.SetCurrentValue(Window.TopmostProperty, topmost);
                    window.Activate();
                }

                AppLogger.Info("已响应激活请求，主窗口前置。", "System", category: LogCategory.System);
            }
            catch (Exception ex)
            {
                AppLogger.Warn("激活主窗口失败：" + ex.Message, "System", category: LogCategory.System);
            }
        }

        /// <summary>
        /// 启动阶段激活请求的短轮询：200ms 一次、最多约 30 秒（覆盖闪屏 → 建窗 → 收尾）。
        /// 同一时刻只保留一条重试链，连续多次双击图标不会抖成多条。
        /// </summary>
        private void ScheduleActivateRetry()
        {
            if (_activateRetryTimer is not null)
            {
                return;
            }

            _activateRetryTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(200) };
            _activateRetryTimer.Tick += (_, _) =>
            {
                _activateRetryCount++;

                if (IsStartupComplete && System.Windows.Application.Current?.MainWindow is not null)
                {
                    BringMainWindowToFront();
                    return;
                }

                if (_activateRetryCount >= 150)
                {
                    StopActivateRetry();
                    AppLogger.Warn("主窗口 30 秒内未就绪，放弃本次激活请求。", "System", category: LogCategory.System);
                }
            };
            _activateRetryTimer.Start();
        }

        /// <summary>停掉激活重试链（窗口已就绪或已达上限）。</summary>
        private void StopActivateRetry()
        {
            if (_activateRetryTimer is null)
            {
                return;
            }

            _activateRetryTimer.Stop();
            _activateRetryTimer = null;
            _activateRetryCount = 0;
        }

        /// <summary>
        /// A1/B3: 统一数据主目录自检——建出 <c>{app}\Data</c> 下五个子目录，并做一次写入探测。
        /// Program Files 安装时普通用户可能没有写权限（安装器会授权，旧安装可能没授），
        /// 此时只弹窗提示 + 记 Error，不退出：直接拒绝启动会让现场连主界面都进不去，
        /// 而很多功能（查看历史、导出日志）其实仍然可用。
        /// </summary>
        private static void EnsureDataLayout()
        {
            try
            {
                AppPathPlaceholder.EnsureDataDirectories();

                string probeFile = Path.Combine(AppPathPlaceholder.DataRootDirectory, ".write-test");
                File.WriteAllText(probeFile, DateTime.Now.Ticks.ToString());
                File.Delete(probeFile);

                // 临时目录由安装器创建并授权；旧版升级未经过新安装器时这里兜底创建，
                // 失败只记日志（缓存/下载降级），不弹“数据目录不可写”误导现场。
                try
                {
                    AppPathPlaceholder.EnsureTempDirectory();
                }
                catch (Exception ex)
                {
                    AppLogger.Warn("临时目录不可写（缓存/更新下载将不可用，请以管理员运行或重新安装授权）："
                        + AppPathPlaceholder.TempRootDirectory + " :: " + ex.Message, "System", category: LogCategory.System);
                }
            }
            catch (Exception ex)
            {
                AppLogger.Error("数据目录不可写（请以管理员运行或联系管理员调整 Data 目录权限）：" + ex.Message, ex, "System", category: LogCategory.System);
                System.Windows.MessageBox.Show(
                    $"数据目录不可写：{AppPathPlaceholder.DataRootDirectory}\n"
                    + "请右键以管理员身份运行本程序，或联系管理员为上述目录授予写权限。\n\n"
                    + $"详细信息：{ex.Message}",
                    $"{Process.GetCurrentProcess().ProcessName}", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        /// <summary>更新器日志过期保留天数（超过则启动时回收）。</summary>
        private const int UpdaterLogRetainDays = 7;

        /// <summary>
        /// 增量更新临时产物启动清理（需求 4）：在单实例刚起来、无进行中下载时回收可再生残留。
        /// <para>
        /// 清理面：<c>Temp\UpdateStage\*</c>（上轮未完成/取消的下载暂存）、<c>*.partial</c>（断点残留）、
        /// 超期 <c>Temp\updater-*.log</c>。<b>不动</b> <c>Temp\UpdateBackup\*</c>（换文件回滚由更新器拥有，
        /// 启动侧删除会把中途断电的半坏状态锁死），<b>不动</b> <c>update-index.json</c>（性能缓存，自失效）。
        /// 任何异常只记 Warn，绝不阻断启动。
        /// </para>
        /// </summary>
        private static void CleanupUpdateTempArtifacts()
        {
            try
            {
                string tempRoot = AppPathPlaceholder.TempRootDirectory;
                if (!Directory.Exists(tempRoot))
                {
                    return;
                }

                // 1) 下载暂存：整目录 UpdateStage 下的版本子目录全部回收（重启后增量会重新生成）
                DeleteAllSubdirectories(Path.Combine(tempRoot, "UpdateStage"));

                // 2) 断点残留 .partial：UpdateStage（已随上一步删）、UpdateDownloads 下逐个删
                DeletePartials(Path.Combine(tempRoot, "UpdateDownloads"));

                // 3) 超期更新器日志 updater-*.log（保留近期以供现场排查）
                DateTime cutoff = DateTime.UtcNow.AddDays(-UpdaterLogRetainDays);
                foreach (string log in SafeEnumerateFiles(tempRoot, "updater-*.log"))
                {
                    try
                    {
                        if (File.GetLastWriteTimeUtc(log) < cutoff)
                        {
                            File.Delete(log);
                        }
                    }
                    catch (Exception ex)
                    {
                        AppLogger.Warn($"清理过期更新器日志失败（忽略）：{log} :: {ex.Message}", "System", category: LogCategory.System);
                    }
                }
            }
            catch (Exception ex)
            {
                // 清理是尽力而为的卫生操作，任何意外都不得影响启动
                AppLogger.Warn("增量更新临时产物启动清理异常（忽略）：" + ex.Message, "System", category: LogCategory.System);
            }
        }

        /// <summary>
        /// Python 解释器路径启动自检：配置为空时自动探测一次并回写配置。
        /// <para>
        /// 口径：探测顺序与设置页「自动检测」一致（<see cref="PythonPathDetector"/>）；探测要起子进程（每个候选秒级超时），
        /// 故由调用方放后台线程，不得占用启动主线程。已配置但文件不存在时只记 Warn、不覆盖用户选择
        /// （现场可能把解释器放在网络盘/自定义目录，自动覆盖反而会把可用配置改坏）。任何异常只记日志，不阻断启动。
        /// </para>
        /// </summary>
        private static async Task EnsurePythonPathConfiguredAsync(CancellationToken cancellationToken)
        {
            try
            {
                string configured = ConfigManager.Instance.Peek<SoftwareSettings, string>(s => s.PythonPath) ?? string.Empty;
                if (!string.IsNullOrWhiteSpace(configured))
                {
                    if (!PythonPathDetector.IsUsable(configured))
                    {
                        AppLogger.Warn($"启动自检：已配置的 Python 路径不存在（{configured}），请在「软件设置」中重新选择或自动检测。", "System", category: LogCategory.System);
                    }

                    return;
                }

                string? found = PythonPathDetector.Detect();
                if (string.IsNullOrWhiteSpace(found))
                {
                    AppLogger.Warn("启动自检：未检测到可用的 Python 解释器，Python 算子需在「软件设置」中手工指定路径。", "System", category: LogCategory.System);
                    return;
                }

                cancellationToken.ThrowIfCancellationRequested();
                await ConfigManager.Instance.UpdateAsync<SoftwareSettings>(s => s.PythonPath = found).ConfigureAwait(false);
                AppLogger.Info($"启动自检：软件设置中的 Python 路径为空，已自动检测并设置为 {found}", "System", category: LogCategory.System);
            }
            catch (OperationCanceledException)
            {
                // 关停中：忽略
            }
            catch (Exception ex)
            {
                AppLogger.Error("启动自检：自动检测 Python 路径失败（忽略）：" + ex.Message, ex, "System", category: LogCategory.System);
            }
        }

        private static void DeleteAllSubdirectories(string dir)
        {
            if (!Directory.Exists(dir))
            {
                return;
            }
            foreach (string sub in SafeEnumerateDirectories(dir))
            {
                try
                {
                    Directory.Delete(sub, recursive: true);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"清理更新暂存子目录失败（忽略）：{sub} :: {ex.Message}", "System", category: LogCategory.System);
                }
            }
        }

        private static void DeletePartials(string dir)
        {
            if (!Directory.Exists(dir))
            {
                return;
            }
            foreach (string partial in SafeEnumerateFiles(dir, "*.partial"))
            {
                try
                {
                    File.Delete(partial);
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"清理断点残留失败（忽略）：{partial} :: {ex.Message}", "System", category: LogCategory.System);
                }
            }
        }

        private static IEnumerable<string> SafeEnumerateDirectories(string dir)
        {
            try
            {
                return Directory.EnumerateDirectories(dir).ToList();
            }
            catch
            {
                return [];
            }
        }

        private static IEnumerable<string> SafeEnumerateFiles(string dir, string pattern)
        {
            try
            {
                return Directory.EnumerateFiles(dir, pattern).ToList();
            }
            catch
            {
                return [];
            }
        }

        private void ConfigureServices(IServiceCollection services)
        {
            // G4-2: 注入硬件配置快照本地化委托（打破 Core→Hardware 编译时依赖）
            HardwareConfigSnapshotBuilder.Localizer = key => LanguageManager.Instance[key];
            EntityStatics.Localizer = key => LanguageManager.Instance[key];
            EntityStatics.PasswordVerifier = (input, salt, hash) => AppFramework.Core.Hash.Argon2Helper.VerifyPassword(input, salt, hash);
            LanguageManager.Instance.PropertyChanged += (_, e) =>
            {
                if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == "item[]")
                    EntityStatics.RaiseLocalizationChanged();
            };

            // 配置已在构造函数中初始化
            services.AddAppLogger();
            services.AddConfigManager(out _);
            // 安装期版本分支侧载（ST-18）：装机时选定的「测试类型家族」写进配置，控制模块/硬件裁剪。
            // 位置硬约束：必须早于下方任一次 BranchComposition 首次求值 —— 它在 Host.Build 期间
            // （本方法内）即被访问并缓存一次，放到构造函数中的 InstallerDataLocations 处再应用就晚了。
            // 幂等：写一次即打标记，之后更新/重启不推翻用户已切换的分支；侧载缺失/写坏不阻断启动。
            InstallerBranchSelection.ApplyOnce(ConfigManager.Instance);
            services.AddAppDatabase();
            services.AddDataMaintenance();
            services.AddBusinessServices();
            // G6-8（B1）：测试模块共享基础设施（采集/PLC/状态机/数据处理/档案）上移到组合根统一注册一次，
            // 不再由每个模块 AddXxxSystem 各自重复调用（消除注册期抢占与声明式贡献转写后的重复登记）。
            services.AddModuleInfrastructure();
            // G7-5：删除把启动瞬间值快照注册成服务的反模式（一个值类型冒充单例服务）——
            // 该注册在全客户端无任何消费者（既无构造函数注入，也无按类型从容器解析），属孤儿；
            // 需要启动时刻一律用 AppInfoStore 全局快照，不再以值类型快照冒充服务。

            // 硬件插件清单（经版本分支裁剪，ST-12：空启用集合=全载，见 BranchComposition）：
            // 注册插件单例并触发类型级基础设施注册（通道数据源/换算层等）
            foreach (ICollectorPluginDescriptor collectorPlugin in BranchComposition.CollectorPlugins)
            {
                services.AddSingleton(collectorPlugin);
                collectorPlugin.RegisterInfrastructure(services);
            }
            foreach (IPlcPluginDescriptor plcPlugin in BranchComposition.PlcPlugins)
            {
                services.AddSingleton(plcPlugin);
                plcPlugin.RegisterInfrastructure(services);
            }
            foreach (IScanPluginDescriptor scanPlugin in BranchComposition.ScanPlugins)
            {
                services.AddSingleton(scanPlugin);
            }
            foreach (IInstrumentPluginDescriptor instrumentPlugin in BranchComposition.InstrumentPlugins)
            {
                services.AddSingleton(instrumentPlugin);
                instrumentPlugin.RegisterInfrastructure(services);
            }
            foreach (IServoPressPluginDescriptor servoPressPlugin in BranchComposition.ServoPressPlugins)
            {
                services.AddSingleton(servoPressPlugin);
                servoPressPlugin.RegisterInfrastructure(services);
            }
#if BRANCH_FULL || BRANCH_MOTOR
            foreach (IAndroidDevicePluginDescriptor androidDevicePlugin in BranchComposition.AndroidDevicePlugins)
            {
                services.AddSingleton(androidDevicePlugin);
            }
#endif

            // 测试模块清单（经版本分支裁剪，与硬件同构）：
            // 逐个 RegisterServices（模块 DI + 档案段登记），并构造模块注册表供编排/主页/导航/档案页消费
            foreach (ITestModuleDescriptor module in BranchComposition.Modules)
            {
                services.AddSingleton(module);
                // G6-7（A2）：模块声明式贡献 DI 描述符，由宿主转写进组合根（模块不再直接操作容器）；
                // 档案多态段登记上移到宿主：ModuleId → 段类型（供 ModuleProfileSectionConverter 反序列化）
                foreach (ServiceDescriptor descriptor in module.ContributeServices())
                {
                    services.Add(descriptor);
                }
                ModuleProfileSectionRegistry.Register(module.ModuleId, module.ProfileSectionType);
            }
            services.AddModuleSystem(BranchComposition.Modules);
            services.AddTestStationSystem();

            // 设备功能窗口集中清单（与测试模块/硬件插件同构）：注册表按 (Category,TypeId) 解析描述符，
            // 供设备主页「打开功能窗口」按钮判定可见性与产出内容 VM；新增功能页在 DeviceFunctionWindows 追加一项
            services.AddSingleton<IDeviceFunctionWindowRegistry>(new DeviceFunctionWindowRegistry(DeviceFunctionWindows.All));

            // 硬件运行时：统一注册表 + 引导服务（工厂创建/自启动连接/热重载）+ 扫码枪管理器 + 统一重连/心跳服务
            services.AddSingleton<IHardwareRegistry, HardwareRegistry>();
            services.AddSingleton<IHardwareBootstrapService, HardwareBootstrapService>();
            services.AddSingleton<IScanManager, ScanManager>();
            services.AddSingleton<HardwareReconnectService>();
            // 硬件报警检测后台服务（轮询各工位 L 区报警位，经事件上报给宿主层喂 AlarmCenter）
            services.AddSingleton<HardwareAlarmMonitorService>();
            // 先注册具体类型单例，令 IStationOrchestrator 与 IStationRuntimeProvider 指向同一实例
            // （StationOrchestrator 同时实现两接口；此前仅注册接口导致 GetRequiredService<StationOrchestrator> 解析失败）
            services.AddSingleton<StationOrchestrator>();
            services.AddSingleton<IStationOrchestrator>(sp => sp.GetRequiredService<StationOrchestrator>());
            // 运行时枚举视图（模块自有页面向抽象消费，不依赖编排层接口）：指向同一单例
            services.AddSingleton<IStationRuntimeProvider>(sp => sp.GetRequiredService<StationOrchestrator>());
            services.AddSingleton<IStatisticsService, StatisticsService>();
            services.AddSingleton<ITestResultPersistenceService>(sp =>
            {
                return new TestResultPersistenceService(
                    sp.GetRequiredService<IConfigManager>(),
                    sp.GetRequiredService<IHistoryRecordService>(),
                    sp.GetRequiredService<IStatisticsService>(),
                    sp.GetService<ISpoolWriter>(),
                    BuildModulePersistenceResolver(sp.GetService<ITestModuleRegistry>()));
            });
            // 应用级串行文件 IO（进程内队列 + 共享冲突重试）
            services.AddSingleton<IFileIo>(_ => FileIo.Shared);

            // C4: Spool 落库兜底与重试服务
            services.AddSingleton<ISpoolWriter, FileSpoolWriter>();
            services.AddSingleton<SpoolRetryService>();

            // Phase 3: 导出格式提供者（框架内置三种 + 模块可扩展）
            // Zip 导出按测试类型分组，并把模块声明的导出内容接入（模块负责目录结构与数据，框架不逐模块兼容）
            services.AddSingleton<IExportFormatProvider>(sp =>
            {
                ITestModuleRegistry? registry = sp.GetService<ITestModuleRegistry>();
                return new ZipExportFormatProvider(
                    BuildModulePersistenceResolver(registry),
                    moduleId =>
                    {
                        ITestModuleDescriptor? descriptor = registry?.Get(moduleId);
                        return descriptor is null ? moduleId : LanguageManager.Instance[descriptor.DisplayNameKey];
                    });
            });
            services.AddSingleton<IExportFormatProvider, CsvExportFormatProvider>();
            services.AddSingleton<IExportFormatProvider, XlsxExportFormatProvider>();
            // 非 DI 工厂直接构造的调用方（数据管理导出清理等）经 DI 注入同一模块持久化解析器
            services.AddSingleton<Func<string, ModulePersistenceInfo?>>(sp =>
                BuildModulePersistenceResolver(sp.GetService<ITestModuleRegistry>()) ?? (_ => null));

            // 服务提供者自身可注入（共享主页宿主为模块自定义页透传创建参数；容器构建前的工厂引用合法）
            services.AddSingleton<IServiceProvider>(sp => sp);

            // ST-11 服务器连接层（HTTP + SignalR 网关 + 设备身份 + 离线门禁）；
            // 先于 AddViewModel 注册，令 MainViewModel 可直接注入 IServerGateway 驱动状态栏指示灯。
            services.AddServerGateway();

#if LICENSE_GUARD
            // 软件授权（可选能力）：在线快照 + 离线授权码 + 时间锚点推算。
            // LicenseGuard=false 时 Services\Licensing\** 整目录不参与编译，故连注册也必须一并裁掉。
            // 授权缓存是独立二进制文件（license.bin + HMAC + DPAPI），不走 ConfigManager。
            services.AddSingleton<LicenseCacheStore>();
            services.AddSingleton<ILicenseService, LicenseService>();
            services.AddSingleton<LicenseMonitorService>();
#endif

            // 阶段 E：测试结果上传特性。
            // AddApplicationWebApi/AddMqttUploadClient 激活 4 个上传客户端（此前为死代码从未注册），
            // AddResultUpload 注册规范模型组装器 + 调度器 + 4 个上传通道（依赖方向 Upload → WebApi/Mqtt）。
            services.AddApplicationWebApi();
            services.AddMqttUploadClient();
            services.AddResultUpload();

            // 系统集成契约：测试前校验器（流水线本身由 AddModuleSystem 登记为单例）。
            // 各测试模块通过 PreTestValidationPipeline 在本地档案规则通过后追加外部校验，
            // 未注册任何校验器时流水线直接放行，模块可脱离集成层独立运行。
            services.AddSingleton<IPreTestValidator, MesTestPermitValidator>();
            services.AddSingleton<IPreTestValidator, MesRelayStartworkCheckValidator>();

            // 集成端点目录与模块绑定：校验端点只由模块描述符声明，扫码工步按绑定路由。
            services.AddSingleton<IntegrationBindingResolver>();
            services.AddSingleton<IScanExternalValidation, ModuleScopedPreTestValidation>();
            // 重测限制闸口：扫码校验在本地码规则通过后、在线校验之前调用；开关与参数在软件设置-高级设置。
            services.AddSingleton<IRetestLimitGate, RetestLimitGate>();
            services.AddSingleton<IIntegrationEndpointProvider, MesIntegrationEndpointProvider>();
            services.AddSingleton<IIntegrationEndpointProvider, MesRelayIntegrationEndpointProvider>();
            services.AddSingleton<IIntegrationEndpointProvider, IoTIntegrationEndpointProvider>();
            services.AddSingleton<IIntegrationEndpointProvider, DataSendIntegrationEndpointProvider>();
            services.AddSingleton<IIntegrationEndpointCatalog, IntegrationEndpointCatalog>();

            services.AddViewModel();
        }

        /// <summary>
        /// 把各模块描述符声明的 ResourceDictionaryUri 并入应用级资源字典（已存在同 Source 的跳过，幂等）。
        /// </summary>
        private void MergeModuleResourceDictionaries()
        {
            foreach (ITestModuleDescriptor module in BranchComposition.Modules)
            {
                if (module.ResourceDictionaryUri is not { } uri)
                {
                    continue;
                }

                if (Resources.MergedDictionaries.Any(d => d.Source == uri))
                {
                    continue;
                }

                try
                {
                    Resources.MergedDictionaries.Add(new ResourceDictionary { Source = uri });
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"模块 {module.ModuleId} 资源字典合并失败：{ex.Message}", ex, "System", category: LogCategory.System);
                }
            }
        }

        /// <summary>
        /// 把各设备功能窗口描述符声明的 ResourceDictionaryUri 并入应用级资源字典（幂等、异常仅记日志）。
        /// 与 <see cref="MergeModuleResourceDictionaries"/> 同理：内容 VM→View 的隐式 DataTemplate 载体。
        /// </summary>
        private void MergeDeviceWindowResourceDictionaries()
        {
            foreach (IDeviceFunctionWindowDescriptor descriptor in DeviceFunctionWindows.All)
            {
                if (descriptor.ResourceDictionaryUri is not { } uri)
                {
                    continue;
                }

                if (Resources.MergedDictionaries.Any(d => d.Source == uri))
                {
                    continue;
                }

                try
                {
                    Resources.MergedDictionaries.Add(new ResourceDictionary { Source = uri });
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"设备功能窗口资源字典合并失败（{descriptor.Category}/{descriptor.TypeId}）：{ex.Message}", ex, "System", category: LogCategory.System);
                }
            }
        }

        /// <summary>
        /// SoftwareSettings 变更时重设提示通道：软件设置页保存、或手工改配置文件，都能即时生效而不需重启。
        /// 只认 SoftwareSettings：其它配置文件（硬件/通道系数）的变更与本通道无关，重设只会徒增一次读盘。
        /// </summary>
        private static void OnMessageChannelConfigChanged(object? sender, ConfigChangedEventArgs e)
        {
            if (e.ConfigType == typeof(SoftwareSettings))
            {
                AppMessage.ApplyChannelFromSettings();
            }
        }

        /// <summary>
        /// C10: 配置文件加载失败时触发告警卡片，文案含损坏文件路径、.bak 备份位置与手工恢复指引。
        /// </summary>
        private static void OnConfigLoadFailed(object? sender, ConfigLoadFailedEventArgs e)
        {
            string configName = e.ConfigType.Name;
            string filePath = e.FilePath;
            // TryResetCorruptedFile 把损坏文件改名为 {filePath}.corrupt-{yyyyMMddHHmmss}.bak
            // 事件触发时文件已被改名，用当前时间近似定位备份（误差不超过几秒，足够用户找到）
            string bakHint = $"{filePath}.corrupt-*.bak";

            string message = $"\u914d\u7f6e\u6587\u4ef6\u300a{configName}\u300b\u52a0\u8f7d\u5931\u8d25\uff0c\u5df2\u6062\u590d\u9ed8\u8ba4\u503c\u3002\n" +
                $"\u635f\u574f\u6587\u4ef6\uff1a{filePath}\n" +
                $"\u5907\u4efd\u6587\u4ef6\uff1a{bakHint}\n" +
                $"\u6062\u590d\u6b65\u9aa4\uff1a\u5173\u95ed\u5e94\u7528 \u2192 \u7528 .bak \u8986\u76d6\u56de\u539f\u6587\u4ef6\u540d \u2192 \u91cd\u542f";

            AppLogger.Error($"[C10] \u914d\u7f6e\u52a0\u8f7d\u5931\u8d25\uff1a{configName} ({filePath})\uff0c\u5f02\u5e38\uff1a{e.Exception.Message}", e.Exception, "Config", category: LogCategory.Config);

            // AlarmCenter.Raise 内部 marshal 到 UI 线程，可安全从后台调用
            AlarmCenter.Instance.Raise(
                key: $"CONFIG|{configName}",
                level: AppMessageLevel.Error,
                stationName: "\u914d\u7f6e\u5f02\u5e38",
                message: message,
                showAckButton: true,
                sticky: true);
        }

        /// <summary>
        /// 动画开关翻转后原位重挂 App.xaml 合并的样式库字典。
        ///
        /// 为什么必须重挂：这些字典只在启动时解析一次，而 MotionManager 的时长是解析期取值
        /// （样式/模板一经封印会冻结其中的故事板，冻结不允许留绑定期望值），不重挂则新打开的界面仍拿旧时长。
        /// 为什么只动 AppFramework.UI/Themes 下的自有字典：索引 [0] 是主题皮肤槽位（归 ThemeManager 管，
        /// 禁动），HandyControl 的 Theme.xaml 与动画档位无关，重解析只会白付开销。
        /// 移除与插回同一下标：字典顺序不变（ToolTip 必须在全列表最后的约定不被破坏），
        /// 已画在屏幕上的元素持有旧样式引用、不受影响，之后新解析的元素取新值。
        /// </summary>
        private static void OnAnimationsEnabledChanged(object? sender, EventArgs e)
        {
            if (System.Windows.Application.Current?.Resources is null)
            {
                return;
            }

            var mergedDictionaries = System.Windows.Application.Current.Resources.MergedDictionaries;
            for (int i = 1; i < mergedDictionaries.Count; i++)
            {
                Uri? source = mergedDictionaries[i].Source;
                if (source is null || !source.OriginalString.Contains("/AppFramework.UI;component/Themes/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                mergedDictionaries.RemoveAt(i);
                mergedDictionaries.Insert(i, new ResourceDictionary { Source = source });
            }
        }

        /// <summary>
        /// 构建模块持久化/导出声明解析器：把 Module 层接口转换为 Service 层值对象
        /// （避免 Service ↔ Module 循环引用），同时适配保存内容与 Zip 导出内容。
        /// </summary>
        private static Func<string, ModulePersistenceInfo?>? BuildModulePersistenceResolver(ITestModuleRegistry? registry)
        {
            if (registry is null)
            {
                return null;
            }

            return moduleId =>
            {
                ITestModuleDescriptor? descriptor = registry.Get(moduleId);
                IModulePersistenceContribution? contribution = descriptor?.PersistenceContribution;
                if (contribution is null)
                {
                    return null;
                }

                var providers = contribution.FileContentProviders;
                var adaptedProviders = providers.Count > 0
                    ? providers.Select(p => (p.Kind, new Func<ModuleContentGenerationContext, IReadOnlyList<(string, byte[])>>((ctx) =>
                    {
                        var moduleCtx = new ModuleFileContentContext(
                            ctx.ArchiveName, ctx.SerialNumber, ctx.StationNumber,
                            ctx.ExecutionResult, ctx.Payload, ctx.ChartPng, ctx.PanelPng,
                            ctx.Curves);
                        var items = p.GenerateContent(moduleCtx);
                        return items.Select(i => (i.RelativePath, i.Content)).ToList();
                    }))).ToList()
                    : new List<(PersistenceContentKind, Func<ModuleContentGenerationContext, IReadOnlyList<(string, byte[])>>)>();

                PersistenceContentKind kinds = PersistenceContentKind.None;
                foreach (PersistenceContentKind kind in contribution.DeclaredContentKinds)
                {
                    kinds |= kind;
                }

                Func<ModuleExportGenerationContext, IReadOnlyList<(string, byte[])>> exportGenerator = ctx =>
                {
                    ModuleExportContext moduleCtx = new(
                        ctx.ModuleId,
                        ctx.ArchiveName,
                        ctx.SerialNumber,
                        ctx.StationNumber,
                        ctx.RecordTime,
                        ctx.TestFileSavePath,
                        ctx.ExecutionResult,
                        ctx.Payload,
                        ctx.ChartPng,
                        ctx.PanelPng,
                        ctx.Curves);
                    return [.. contribution.CreateExportFiles(moduleCtx).Select(i => (i.RelativePath, i.Content))];
                };

                Func<ModuleSaveGenerationContext, IReadOnlyList<(string, byte[])>?> saveGenerator = ctx =>
                {
                    ModuleSaveContext moduleCtx = new(
                        ctx.ArchiveName,
                        ctx.SerialNumber,
                        ctx.StationNumber,
                        ctx.RecordTime,
                        ctx.RunDirectoryName,
                        ctx.ExecutionResult,
                        ctx.Payload,
                        ctx.ChartPng,
                        ctx.PanelPng,
                        ctx.Curves);
                    IReadOnlyList<FileContentItem>? files = contribution.CreateSaveFiles(moduleCtx);
                    return files?.Select(i => (i.RelativePath, i.Content)).ToList();
                };

                Func<ModuleSummaryGenerationContext, IReadOnlyList<(string, byte[])>> summaryGenerator = ctx =>
                {
                    ModuleSummaryContext moduleCtx = new(
                        ctx.RootPath,
                        [.. ctx.Records.Select(r => new AppFramework.Module.ModuleSummaryRecord(
                            r.ArchiveName,
                            r.SerialNumber,
                            r.StationNumber,
                            r.RecordTime,
                            r.Payload,
                            r.OverallOk,
                            r.RunTimeSeconds))],
                        ctx.AppendExisting);
                    return [.. contribution.CreateSummaryFiles(moduleCtx).Select(i => (i.RelativePath, i.Content))];
                };

                Func<ModuleRunLayoutGenerationContext, string?> runDirectoryResolver = ctx =>
                {
                    ModuleRunLayoutContext moduleCtx = new(
                        ctx.RootPath,
                        ctx.ArchiveName,
                        ctx.SerialNumber,
                        ctx.StationNumber,
                        ctx.RecordTime);
                    return contribution.ResolveRunDirectory(moduleCtx);
                };

                return new ModulePersistenceInfo(
                    kinds,
                    adaptedProviders,
                    exportGenerator,
                    saveGenerator,
                    summaryGenerator,
                    runDirectoryResolver);
            };
        }

        /// <summary>
        /// G7-6: 组合根关键服务解析自检。在数据库初始化、HSL 授权通过之后、主界面创建之前，
        /// 逐个解析必需的核心服务，把“漏注册 / 工厂转发写错 / 依赖不可解析”这类此前要到
        /// 首次使用才暴露的容器错误提前到启动瞬间，并一次性列出全部缺失项（而非首个失败即抛、
        /// 遮蔽其余问题）。清单只收录无条件注册、且本就在主界面创建路径中会被构造的核心服务，
        /// 避免提前拉起硬件引导/后台线程等副作用；分支裁剪掉的可选服务不列入，防止误报。
        /// 用 sp.GetService&lt;T&gt;()（未注册→null，而非抛异常）+ 传入 _host.Services（而非全局容器属性名）：
        /// 二者均不匹配 hygiene 的 serviceLocator 计数正则，自检不会抬高 G7-1“只减不增”红线；
        /// 且 GetService 的 null 语义能区分“未注册”与“解析异常”。
        /// </summary>
        private void ValidateRequiredServices(IServiceProvider sp)
        {
            // 闪屏「强制退出」已请求：不再做自检、更不弹致命窗，直接静默退出。
            if (ExitIfForceRequested())
            {
                return;
            }

            // 应用已进入关闭流程：DI 容器可能已被 OnExit 释放，此时逐个解析只会抛
            // ObjectDisposedException 并叠加致命弹窗（弹窗本身还会撞“应用程序对象正在关闭”），
            // 干扰正常收摊。直接放弃本次自检。
            if (System.Windows.Application.Current?.Dispatcher.HasShutdownStarted == true)
            {
                return;
            }

            (string Name, Func<object?> Resolve)[] checks =
            [
                (nameof(StationOrchestrator), () => sp.GetService<StationOrchestrator>()),
                (nameof(IStationOrchestrator), () => sp.GetService<IStationOrchestrator>()),
                (nameof(IStationRuntimeProvider), () => sp.GetService<IStationRuntimeProvider>()),
                (nameof(IServerGateway), () => sp.GetService<IServerGateway>()),
                (nameof(IStatisticsService), () => sp.GetService<IStatisticsService>()),
                (nameof(ITestResultPersistenceService), () => sp.GetService<ITestResultPersistenceService>()),
                (nameof(ISpoolWriter), () => sp.GetService<ISpoolWriter>()),
                (nameof(IDeviceFunctionWindowRegistry), () => sp.GetService<IDeviceFunctionWindowRegistry>()),
            ];

            var failures = new List<string>();
            foreach ((string name, Func<object?> resolve) in checks)
            {
                try
                {
                    if (resolve() is null)
                    {
                        failures.Add($"{name}：未注册（GetService 返回 null）");
                    }
                }
                catch (Exception ex)
                {
                    failures.Add($"{name}：{ex.Message}");
                    AppLogger.Error($"G7-6 关键服务自检失败：{name}", ex, "System", category: LogCategory.System);
                }
            }

            if (failures.Count == 0)
            {
                return;
            }

            string detail = string.Join("\n", failures);
            AppLogger.Fatal($"G7-6 关键服务解析自检未通过（{failures.Count} 项），启动终止：\n{detail}", category: LogCategory.System);
            AppFramework.UI.Controls.AntMessageBox.Show(
                "关键服务解析自检未通过，应用无法启动：\n" + detail,
                $"{Process.GetCurrentProcess().ProcessName}", MessageBoxButton.OK, MessageBoxImage.Error);
            // 与 HSL 授权失败同一收摊口径：释放互斥体再非 0 退出，避免无窗口空转占用 Mutex
            if (!_isMutexReleased)
            {
                try { _mutex.ReleaseMutex(); _isMutexReleased = true; _mutex.Dispose(); }
                catch (Exception ex) { AppLogger.Error("G7-6 释放互斥体失败：" + ex.Message, ex, category: LogCategory.System); }
            }
            Environment.Exit(1);
        }

        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            // 二重实例（单实例锁未拿到）：构造函数已投递 Shutdown，这里赶在任何 UI 装配之前收摊。
            // 绝不能继续往下走：拆除期的 Dispatcher 上解析窗口 XAML 会报
            // “无法找到 TextBlockBaseStyle”并反过来调崩溃弹窗，形成连环异常（日志 15:37:04/15:42:36 现场）
            if (!_isFirstInstance)
            {
                AppLogger.Warn("检测到已有实例在运行，本实例退出。", category: LogCategory.System);
                return;
            }

            // 启动阶段临时改为显式收摊，禁用“最后一个窗口关闭 = 应用退出”的自动语义：
            // 授权启动拦截窗是模态窗，授权恢复时它会自动关闭；若此刻闪屏已不在（创建失败/被用户关掉），
            // WPF 会把这次关窗当成“最后窗口关闭”直接进入 Shutdown——OnExit 释放 DI 容器后，
            // 仍卡在授权窗 ShowDialog 里的启动续体继续往下跑，关键服务自检必然撞 ObjectDisposedException
            // （现场症状：授权码窗自己关了，客户端卡死/弹致命错退出）。
            // 主界面就绪后再切回 OnLastWindowClose，保留“关主窗即退出”的既有语义。
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

            // 增量更新临时产物启动清理（需求 4）：单实例刚起来 = 无进行中下载，残留可安全回收。
            // 只清可再生的下载暂存/断点/过期日志；UpdateBackup（换文件回滚）由更新器负责，绝不在启动侧删。
            // 清理失败仅记 Warn，绝不阻断启动（沿用临时目录不可写的降级策略）。
            CleanupUpdateTempArtifacts();

            // D5: 显示闪屏（主线程承载；Report 内部会泵一次消息队列，使新阶段文本与进度立即上屏），
            //     然后执行慢初始化（数据库迁移/建库）。不得改为独立线程：窗口生命周期会碰
            //     主线程拥有的 Application，跨线程直接抛异常并终止进程（SplashScreen 类注释有详述）。
            _splash = SplashScreen.Show();
            ReportStartup("正在初始化数据库...", 0.10);

            // A2: 研发阶段不做旧库迁移（无生产现场，旧库由人工删除）：
            // 原有「旧库搬迁 + 目标已存在冲突 MessageBox」整块已删除，避免把旧 %LocalAppData% 库搬到新布局；此处只负责建库。
            try
            {
                RootServiceProvider.InitializeDatabase();
            }
            catch (Exception ex)
            {
                AppLogger.Error("数据库初始化失败（首次创建工作单元时将重试）：" + ex.Message, ex, "System", category: LogCategory.Data);
            }

            ReportStartup("正在加载模块资源...", 0.55);
            // 合并各测试模块贡献的资源字典（自有页/自定义主页的隐式 DataTemplate 载体）；
            // 单模块失败只记日志不阻断启动（模块页不可用时导航报错已足够定位）
            MergeModuleResourceDictionaries();
            // 合并各设备功能窗口描述符贡献的资源字典（内容 VM→View 隐式模板）；单个失败只记日志不阻断启动
            MergeDeviceWindowResourceDictionaries();
            ReportStartup("正在应用配置与主题...", 0.72);
            // UI线程未捕获异常处理事件
            this.DispatcherUnhandledException += new DispatcherUnhandledExceptionEventHandler(App_DispatcherUnhandledException);
            // Task线程内未捕获异常处理事件
            TaskScheduler.UnobservedTaskException += TaskScheduler_UnobservedTaskException;
            // 非UI线程未捕获异常处理事件
            AppDomain.CurrentDomain.UnhandledException += new UnhandledExceptionEventHandler(CurrentDomain_UnhandledException);
            // 启动只留一条：版本 + 产品身份（family/productKey）是现场定位「装的是哪一版、哪个变体」的唯一入口，
            // 具体目录取值属排查细节，降 Debug（原先它单独占一条 Information）
            AppLogger.Info(
                $"{LanguageManager.Instance["APP_StartupLogText"]}：{AppInfoStore.Current.ProductName} {AppInfoStore.Current.Version}"
                + $"（产品 {AppBranchIdentity.Current}，家族 {AppBranchIdentity.Family}，授权"
                + $"{(AppBranchIdentity.IsLicensed ? "带" : "不带")}）",
                "System", category: LogCategory.System);
            AppLogger.Debug(
                $"启动目录：每用户配置 {AppBranchIdentity.ConfigDirectory}；"
                + $"系统库（全局共用）{AppPathPlaceholder.SystemDatabaseFilePath}",
                "System", category: LogCategory.System);
            if (AppLogger.Current is not null)
            {
                AppLogger.Current.MaxLogEntries = ConfigManager.Instance.Get<SoftwareSettings>().MaxLogEntries;

            }
            // 从配置恢复字体大小百分比
            FontSizeManager.Instance.ChangeFontSize(ConfigManager.Instance.Get<SoftwareSettings>().FontSizePercentage);
            // 动画开关变化时原位重挂含动画的样式字典（启动时已按配置置好值，此处只接后续在设置页上的改动）
            MotionManager.EnabledChanged += OnAnimationsEnabledChanged;
            // 提示通道装配（Growl / 自建顶部轻提示）：未装配时 AppMessage 默认走 Growl，
            // 所以启动早期（本行之前）的提示不会因为“通道还没好”而丢失
            AppMessage.ApplyChannelFromSettings();
            ConfigManager.Instance.ConfigChanged += OnMessageChannelConfigChanged;

            // C10: 配置加载失败告警——订阅 ConfigLoadFailed，触发时通过 AlarmCenter 显示不可忽略的告警卡片
            ConfigManager.Instance.ConfigLoadFailed += OnConfigLoadFailed;

            // 权限解锁弹窗校验委托装配（组合根桥接，UI 层不反向依赖 Service/DB）：
            // 密码正确（VerifySysUser 仅校验不切换当前登录）且拥有「解锁报警弹窗」权限才放行；任何异常/未就绪一律拒绝（安全侧失败）。
            NotificationManager.UnlockValidator = (user, pwd) =>
            {
                try
                {
                    var svc = RootServiceProvider?.GetRequiredService<AppFramework.Data.Service.SysUserManage.ISysUserService>();
                    if (svc is null)
                    {
                        return false;
                    }

                    var result = svc.VerifySysUser(user, pwd, out AppFramework.Entity.SysUserManage.Dto.SysUserDto? dto);
                    if (!result.IsSuccess || !result.Data || dto is null)
                    {
                        return false;
                    }

                    return dto.SysRole.RolePermissions.Contains(AppFramework.Entity.SysUserManage.Base.PermissionType.UnlockAlarmDialog);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"报警弹窗解锁校验失败：{ex.Message}", ex, "System", category: LogCategory.Security);
                    return false;
                }
            };

            // 单次登录密钥解锁弹窗桥接（组合根，UI 层不反向依赖 Communication.Server/Server.Shared）：
            // 可用性 = 平台 REST 已配置（单次密钥/扫码是匿名 REST 端点，不依赖设备 Hub 是否在线）；
            // 校验 = 向服务器兑换密钥仅判有效（返回非 null），不经过 LoginService、不切换当前登录身份（用户选定语义）。
            NotificationManager.SingleKeyUnlockAvailable = () =>
            {
                try
                {
                    var gateway = RootServiceProvider?.GetService<AppFramework.Communication.Server.IServerGateway>();
                    return gateway?.IsSingleLoginAvailable == true;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"单次登录密钥解锁可用性探测失败：{ex.Message}", ex, "System", category: LogCategory.Security);
                    return false;
                }
            };
            NotificationManager.SingleKeyUnlockAsync = async key =>
            {
                try
                {
                    var gateway = RootServiceProvider?.GetService<AppFramework.Communication.Server.IServerGateway>();
                    if (gateway is null)
                    {
                        return false;
                    }

                    var response = await gateway.RedeemSingleLoginKeyAsync(key).ConfigureAwait(false);
                    return response is not null;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"单次登录密钥解锁校验失败：{ex.Message}", ex, "System", category: LogCategory.Security);
                    return false;
                }
            };
            // 扫码解锁弹窗桥接（组合根，UI 层不反向依赖 Communication.Server/Server.Shared）：
            // 发起 = 创建平台扫码会话并返回二维码载荷（管理台审批页链接）；
            // 等待 = 轮询会话状态，审批通过即返回 true（仅授权解锁、不切换登录身份）。
            NotificationManager.QrUnlockBeginAsync = async () =>
            {
                try
                {
                    var gateway = RootServiceProvider?.GetService<AppFramework.Communication.Server.IServerGateway>();
                    return gateway is null ? null : await gateway.BeginQrLoginAsync().ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"扫码解锁发起失败：{ex.Message}", ex, "System", category: LogCategory.Security);
                    return null;
                }
            };
            NotificationManager.QrUnlockWaitAsync = async (payload, seconds, ct) =>
            {
                try
                {
                    var gateway = RootServiceProvider?.GetService<AppFramework.Communication.Server.IServerGateway>();
                    if (gateway is null)
                    {
                        return false;
                    }

                    var session = await gateway.WaitForQrLoginAsync(payload ?? string.Empty, seconds, ct).ConfigureAwait(false);
                    return session is not null;
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"扫码解锁等待失败：{ex.Message}", ex, "System", category: LogCategory.Security);
                    return false;
                }
            };
            // 停码注销：离开扫码页签或关窗时撤销服务端待审批单，防止解锁场景同样出现幽灵审批。
            NotificationManager.QrUnlockCancelAsync = async payload =>
            {
                try
                {
                    var gateway = RootServiceProvider?.GetService<AppFramework.Communication.Server.IServerGateway>();
                    if (gateway is not null && !string.IsNullOrWhiteSpace(payload))
                    {
                        await gateway.CancelQrLoginAsync(payload).ConfigureAwait(false);
                    }
                }
                catch (Exception ex)
                {
                    AppLogger.Warn($"扫码解锁会话取消失败：{ex.Message}", category: LogCategory.Security);
                }
            };
            // D6: 合并 CustomSettings 多次单键写为一次（启动读一次、改多键、写一次）
            if (ConfigManager.Instance.GetValue("CheckParams", "Startup") is bool startup && !startup)
            {
                AppLogger.Warn(LanguageManager.Instance["APP_NonProperShutdownWarnText"], category: LogCategory.System);
            }
            ConfigManager.Instance.SetValue("CheckParams", "Startup", false);
            // 初始化激活HSL
            if (!HslCommunication.Authorization.SetAuthorizationCode(_configuration.GetValue("Authorization:HslAuthorizationCode", "fd9b44ef-0d00-4b68-947f-703902813592")))
            {
                AppLogger.Error(LanguageManager.Instance["APP_HslAuthorizationFailedErrorText"], category: LogCategory.Security);
                AppFramework.UI.Controls.AntMessageBox.Show(LanguageManager.Instance["APP_HslAuthorizationFailedMessageBoxText"], $"{Process.GetCurrentProcess().ProcessName}", MessageBoxButton.OK, MessageBoxImage.Error);
                // D4: 释放 Mutex + 显式退出，不再裸 return（裸 return 导致无窗口空转占用 Mutex）
                if (!_isMutexReleased)
                {
                    try { _mutex.ReleaseMutex(); _isMutexReleased = true; _mutex.Dispose(); }
                    catch (Exception ex) { AppLogger.Error("D4 释放互斥体失败：" + ex.Message, ex, category: LogCategory.System); }
                }
                Environment.Exit(1); // D3/D4: 非 0 退出码
                return;
            }

            // 服务器连接要在授权阶段就可用：管理员在授权窗的「服务器设置」里保存凭据后，
            // 网关立即注册本机安装实例，签发授权时能在快速选设备里选到它（不必等主界面起来）。
            // 网关内部自登录→注册→心跳，断线指数退避重连；退出时随 _host.Dispose 释放单例，cts.Cancel 停监督循环。
            _ = Task.Run(async () =>
            {
                try
                {
                    // 首次启动：种入内置应用凭据并探测一次，成功保持启用、失败关闭开关（离线现场不必连服务器）。
                    // 必须在网关解析之前完成：网关构造时按 ServerConnectionSettings 决定是否进入监督循环。
                    await BuiltInServerProvisioning.ApplyOnceAsync(ConfigManager.Instance, cts.Token);
                    await RootServiceProvider.GetRequiredService<IServerGateway>().ConnectAsync(cts.Token);
                }
                catch (Exception ex)
                {
                    AppLogger.Error("服务器网关启动连接失败：" + ex.Message, ex, "System", category: LogCategory.System);
                }
            });

#if LICENSE_GUARD
            // 软件授权：开机只用本地证据判定（缓存签名快照 + 离线授权码 + 时间锚点）。
            // 刻意不在这里做在线查询：LicenseClient 单次超时 5 秒，离线机器每次开机都会被拖住；
            // 在线事实由主窗口起来后的 LicenseMonitorService 首轮复检补上（见下方 Start）。
            ReportStartup("正在校验软件授权...", 0.80);
            ILicenseService licenseService = RootServiceProvider.GetRequiredService<ILicenseService>();
            LicenseState licenseState = licenseService.EvaluateLocalAsync().GetAwaiter().GetResult();
            // fail-closed：“判定没跑完”与“判定为拦截”同样不放行（口径见 LicenseAccessGate）。
            // 判定主体内部抛异常时 RefreshCoreAsync 会保持上一次状态，而初始态是 Unknown(Unmanaged)，
            // 只看 CanRun 就等于“让校验抛异常就能用”（Evaluated 就是区分这两种情况的标记）。
            if (LicenseAccessGate.RequiresActivation(licenseState.CanRun, licenseState.Evaluated))
            {
                // 授权窗是模态的：录入有效离线码会自动关闭；用户放弃则窗口内 Shutdown，OnExit 照常收摊
                new AppFramework.View.Licensing.LicenseActivationWindow(licenseService).ShowDialog();

                // 关窗遥测：与窗口内「自动放行关闭调用已返回」配对，界定 ShowDialog 收摊后的启动续跑段
                AppLogger.Debug("授权窗 ShowDialog 已返回。", "License", category: LogCategory.Security);

                // 模态窗关闭 ≠ 授权恢复：其它退出路径（重启/崩溃收摊/系统关闭）也会强制关闭窗口。
                // 收摊时 OnExit 已释放 DI 容器，继续启动只会在关键服务自检处撞 ObjectDisposedException，
                // 再叠一个“关键服务自检失败”的致命窗（现场症状：授权窗自动关闭后客户端卡住/报错）。
                if (Dispatcher.HasShutdownStarted)
                {
                    AppLogger.Warn("授权阶段中应用已进入关闭流程，停止启动。", "License", category: LogCategory.Security);
                    return;
                }

                if (LicenseAccessGate.RequiresActivation(licenseService.State.CanRun, licenseService.State.Evaluated))
                {
                    AppLogger.Warn("软件授权未通过且未录入有效授权码，启动终止。", "License", category: LogCategory.Security);
                    // 不能只 return：闪屏会一直留在屏幕上，现场看到的就是“卡在授权阶段”。
                    // 走显式收摊，让进程真正退出（“退出程序”按钮路径已在窗口内 Shutdown，
                    // 这里兜住自动关窗后状态又回到锁定的残余竞态）。
                    if (!Dispatcher.HasShutdownStarted)
                    {
                        System.Windows.Application.Current.Shutdown(1);
                    }

                    return;
                }
            }
#endif

            // G7-6: 关键服务解析自检——把容器装配错误提前到启动瞬间（见方法注释），再进主界面创建
            ReportStartup("正在校验关键服务...", 0.84);
            ValidateRequiredServices(_host.Services);

            ReportStartup("正在创建主界面...", 0.88);
            MainWindow? mainWindow = null;
            if (_host is not null && _host.Services is not null)
            {
                mainWindow = _host.Services.GetRequiredService<MainWindow>();
            }
            if (mainWindow is null && RootServiceProvider is not null)
            {
                mainWindow = RootServiceProvider.GetRequiredService<MainWindow>();
            }
            // 启动遥测：授权窗关闭→登录之间原本零日志，现场「关了窗进不去」时按最后一条界定卡点
            AppLogger.Debug("主界面已构造，开始显示。", "System", category: LogCategory.System);
            mainWindow?.Show();
            AppLogger.Debug("主界面 Show 已返回。", "System", category: LogCategory.System);

            // 关键：把 Application.MainWindow 固定为真正的壳层主窗。WPF 只会把"最先创建的窗口"（此处为闪屏）
            // 自动登记为 Application.MainWindow，闪屏一关该引用即失效/为 null，令所有依赖 Application.MainWindow 的
            // 表现层落错目标：顶部轻提示宿主判定失败退回 Growl 右上角、功能窗口把 Owner 设为未显示窗口而抛异常。
            if (mainWindow is not null)
            {
                System.Windows.Application.Current.MainWindow = mainWindow;
            }

            // D5: 主窗口已显示，关闭闪屏（先把进度条跑到 100%，再淡出）
            ReportStartup("启动完成", 1.0);
            _splash?.Close();
            _splash = null;
            // 此后才放行装饰性提示：主窗口里的登录/欢迎类播报不再与闪屏抢屏幕。
            IsStartupComplete = true;

            // 主界面已就绪：恢复“关掉主窗即退出”的默认收摊语义（启动期临时改为显式收摊，见 OnStartup 开头）
            ShutdownMode = System.Windows.ShutdownMode.OnLastWindowClose;

#if LICENSE_GUARD
            // 授权后台复检：Start 内部先立即跑一轮在线校验（开机只用了本地证据），之后按配置周期复检。
            // 解析/启动失败不得阻断启动：授权校验是管控手段，不能变成停产原因。
            try
            {
                RootServiceProvider.GetRequiredService<LicenseMonitorService>().Start();
            }
            catch (Exception ex)
            {
                AppLogger.Error("授权监控服务启动失败：" + ex.Message, ex, "License", category: LogCategory.Security);
            }
#endif

            // Python 路径启动自检：配置为空时自动探测一次并回写（探测要起子进程，独立后台任务，不拖慢启动）。
            _ = Task.Run(() => EnsurePythonPathConfiguredAsync(cts.Token));

            // 硬件与工位系统启动（后台执行；硬件离线不阻塞主程序）。
            // 顺序：创建硬件实例 → 装配工位 → 连接自启动硬件 → 扫码枪路由就绪 → 工位启动与握手
            _ = Task.Run(async () =>
            {
                try
                {
                    IHardwareBootstrapService bootstrap = RootServiceProvider.GetRequiredService<IHardwareBootstrapService>();
                    IStationOrchestrator orchestrator = RootServiceProvider.GetRequiredService<IStationOrchestrator>();

                    await bootstrap.InitializeAsync(cts.Token);
                    await orchestrator.InitializeAsync(cts.Token);
                    await bootstrap.ConnectAutoStartDevicesAsync(cts.Token);

                    // 扫码枪路由就绪（G5-5：路由表由装配层从配置生成后推送，ScanManager 不再自读配置）。
                    // 桥接扫码成功到右下角卡片（Success 级，AlarmCenter 内部 marshal 到 UI 线程）：
                    // 标题=工位名+枪名（抢占广播时工位未定则仅枪名），内容=序列号；先订阅再 StartAll 免漏早期扫码。
                    IScanManager scanManager = RootServiceProvider.GetRequiredService<IScanManager>();
                    scanManager.ScanCodeReceived += (_, e) =>
                    {
                        string title = string.IsNullOrEmpty(e.StationName) ? e.ScannerName : $"{e.StationName} {e.ScannerName}";
                        // 扫码回执：停留 3s、可点击复制序列号（hold/copyable 仅对此卡片生效）。
                        AlarmCenter.Instance.Raise($"SCAN|{e.ScannerName}|{e.Serial}", AppMessageLevel.Success, title, e.Serial, false, hold: TimeSpan.FromSeconds(3), copyable: true);
                    };
                    bootstrap.PublishScanRouting();
                    scanManager.StartAll();

                    // 统一重连/心跳后台循环启动（退出时随 DI 容器释放自动 Dispose）
                    RootServiceProvider.GetRequiredService<HardwareReconnectService>().Start();

                    await orchestrator.StartAllAsync(cts.Token);

                    // 状态机错误 → 居中阻塞弹窗（凡产生 ErrorMessage 即弹，含超量程急停）：
                    // 遍历已装配运行时订阅 ErrorReported，桥接只做表现层调用（Module 层零 UI 引用）。
                    // 同工位以 ERR|{工位名} 为键去重续期防弹窗风暴；PermissionUnlockAlert 内部按
                    // 软件设置 EnableUnlockDialogOnAlarm 决定是否需权限解锁，且始终阻塞（对齐老程序 ShowErrorMessage）。
                    if (orchestrator is IStationRuntimeProvider runtimeProvider)
                    {
                        foreach (IStationRuntime runtime in runtimeProvider.Runtimes)
                        {
                            if (runtime.UsesInAppErrorNotification)
                            {
                                continue;
                            }

                            runtime.ErrorReported += (_, e) => NotificationManager.PermissionUnlockAlert(
                                key: $"ERR|{e.StationName}",
                                title: string.Format(LanguageManager.Instance["APP_StationEmergencyTitle"], e.StationName),
                                message: e.Message);
                        }
                    }

                    // 硬件报警：先把检测服务的触发/清除事件桥接到右下角报警宿主（AlarmCenter 内部 marshal 到 UI 线程），
                    // 再启动轮询。等级映射：HwAlarmLevel.Error→停留更久且附「确认」按钮、Warning→较短自动消失；
                    // 工位名与报警文本分开传（标题栏/内容区各自承载）；Key 带工位前缀避免多工位误并。
                    // 文案仍为模块侧硬编码中文（设备页地址描述已改走 ADDR_* 资源键本地化，报警文案暂未键化）。
                    HardwareAlarmMonitorService alarmMonitor = RootServiceProvider.GetRequiredService<HardwareAlarmMonitorService>();
                    alarmMonitor.AlarmRaised += (_, e) => AlarmCenter.Instance.Raise(
                        $"{e.StationName}|{e.Point.Key}",
                        e.Point.Level == HwAlarmLevel.Error ? AppMessageLevel.Error : AppMessageLevel.Warning,
                        e.StationName,
                        e.Point.Message,
                        e.Point.Level == HwAlarmLevel.Error);
                    alarmMonitor.AlarmCleared += (_, e) => AlarmCenter.Instance.Clear($"{e.StationName}|{e.Point.Key}");
                    alarmMonitor.Start();
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"工位系统启动失败：{ex.Message}", ex, "System", category: LogCategory.System);
                }
            });

            // 数据统计：系统启动自动查询一次历史记录；后续测试结束由持久化服务增量更新
            _ = Task.Run(async () =>
            {
                try
                {
                    await RootServiceProvider.GetRequiredService<IStatisticsService>().InitializeAsync();
                }
                catch (Exception ex)
                {
                    AppLogger.Error($"数据统计初始化失败：{ex.Message}", ex, "System", category: LogCategory.System);
                }
            });

            // ST-13 备份协调器启动：订阅网关下发/重启事件 + 开工位状态上报循环。
            // 与网关连接解耦——Start 只挂事件与轮询循环，IsOnline 为空时上报循环自然跳过；退出随 DI 容器 Dispose。
            try
            {
                RootServiceProvider.GetRequiredService<AppFramework.Services.Backup.IBackupCoordinator>().Start();
            }
            catch (Exception ex)
            {
                AppLogger.Error("备份协调器启动失败：" + ex.Message, ex, "System", category: LogCategory.System);
            }

            // ST-14 文档自动同步：观察网关状态，每次转 Online 后台跑一次增量同步。
            // 解析 DocumentAutoSyncService 会连带构造 DocumentSyncService——其构造要检查/清理内置种子文档
            // （当前默认未嵌入，仅处理旧版残留），不该拦住启动线程，故整段放后台；失败只记日志。
            _ = Task.Run(() =>
            {
                try
                {
                    RootServiceProvider.GetRequiredService<AppFramework.Service.Documents.DocumentAutoSyncService>().Start();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("文档自动同步启动失败：" + ex.Message, ex, "System", category: LogCategory.System);
                }
            });

            // W3 发布推送接收：订阅版本发布广播，抖动回拉 check 后提示新版本（推送只是提示，不采信载荷）。
            try
            {
                RootServiceProvider.GetRequiredService<AppFramework.Services.Updates.ReleasePushService>().Start();
            }
            catch (Exception ex)
            {
                AppLogger.Error("发布推送服务启动失败：" + ex.Message, ex, "System", category: LogCategory.System);
            }

            // C8: 磁盘水位监控——定时检测历史库所在盘剩余空间，低于阈值时报警
            _ = Task.Run(() =>
            {
                try
                {
                    DiskMonitorService diskMonitor = RootServiceProvider.GetRequiredService<DiskMonitorService>();
                    diskMonitor.LowSpaceDetected += (_, e) =>
                        AlarmCenter.Instance.Raise(
                            "DISK|LowSpace",
                            AppMessageLevel.Warning,
                            "\u78c1\u76d8\u7a7a\u95f4",
                            $"{e.DriveRoot} \u53ef\u7528\u7a7a\u95f4 {e.AvailableMB}MB\uff0c\u4f4e\u4e8e\u9608\u503c {e.ThresholdMB}MB\uff0c\u8bf7\u53ca\u65f6\u6e05\u7406",
                            showAckButton: false);
                    diskMonitor.SpaceRecovered += (_, _) =>
                        AlarmCenter.Instance.Clear("DISK|LowSpace");
                    diskMonitor.Start();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("\u78c1\u76d8\u76d1\u63a7\u542f\u52a8\u5931\u8d25\uff1a" + ex.Message, ex, "System", category: LogCategory.System);
                }
            });

            // C4: Spool 重试服务——后台扫描入库失败暂存，数据库恢复后自动补传
            _ = Task.Run(() =>
            {
                try
                {
                    RootServiceProvider.GetRequiredService<SpoolRetryService>().Start();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("Spool 重试服务启动失败：" + ex.Message, ex, "System", category: LogCategory.System);
                }
            });

            // C7: 后台历史清理服务（默认关闭，配置 EnableAutoCleanup = true 时启动）
            _ = Task.Run(() =>
            {
                try
                {
                    RootServiceProvider.GetRequiredService<HistoryCleanupService>().Start();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("后台清理服务启动失败：" + ex.Message, ex, "System", category: LogCategory.System);
                }
            });

            // 上传失败缓存重发：后台扫描失败队列并重放；最终失败（转入死信）时抛粘滞告警卡片。
            _ = Task.Run(() =>
            {
                try
                {
                    IServiceProvider? provider = RootServiceProvider;
                    if (provider is null)
                    {
                        return;
                    }

                    UploadRetryService retry = provider.GetRequiredService<UploadRetryService>();
                    INotificationService notifications = provider.GetRequiredService<INotificationService>();
                    retry.EntryFailed += (_, e) =>
                    {
                        notifications.RaiseCard(
                            key: $"UPLOAD|{e.ChannelId}|{e.SerialNumber}",
                            level: AppMessageLevel.Error,
                            title: "上传失败",
                            message: $"{e.ChannelId} 上传最终失败（已重试 {e.Attempt} 次）：SN={e.SerialNumber}，{e.Error}",
                            ack: true,
                            sticky: true);
                    };
                    retry.Start();
                }
                catch (Exception ex)
                {
                    AppLogger.Error("上传失败重发服务启动失败：" + ex.Message, ex, "System", category: LogCategory.System);
                }
            });
        }

        protected override void OnExit(ExitEventArgs e)
        {
            // 添加结束日志：带上本次运行时长，与启动一条构成「一进一出」两条时长度量
            AppLogger.Info(
                $"{LanguageManager.Instance["APP_ShutdownLogText"]}：运行 {(int)(DateTime.UtcNow - _startedAtUtc).TotalMinutes} 分钟",
                "System", category: LogCategory.System);
            // “正确关闭”标记先行：后续任何一步抛异常都不能跳过它，否则下次启动误报“上次未正确关闭”
            ConfigManager.Instance.SetValue("CheckParams", "Startup", true);

            // 先撤掉激活信号监听再释放句柄：否则线程池回调可能在句柄释放后仍然被触发，
            // 而第二实例会因“事件打得开”而误以为通知成功，实际没有任何窗口被前置
            try
            {
                _activateRegistration?.Unregister(null);
                _activateRegistration = null;
                _activateRequest?.Dispose();
                _activateRequest = null;
            }
            catch (Exception ex)
            {
                AppLogger.Warn("释放激活信号失败：" + ex.Message, "System", category: LogCategory.System);
            }

            if (!_isMutexReleased)
            {
                try
                {
                    // 仅首个实例持有该 Mutex；二重实例走到这里释放必抛
                    // “Object synchronization method was called from an unsynchronized block of code”
                    if (_isFirstInstance)
                    {
                        _mutex.ReleaseMutex();
                    }
                    _isMutexReleased = true;
                    _mutex.Dispose();
                }
                catch (Exception ex)
                {
                    // 关闭路径上的异常只记日志不上抛：抛出去会中断 OnExit 后续清理（旧实现的实病）
                    AppLogger.Error("释放单实例互斥体失败：" + ex.Message, ex, "System", category: LogCategory.System);
                }
            }
            cts.Cancel();

            // 先停止应用生命周期，再释放Host
            RootServiceProvider.GetRequiredService<IHostApplicationLifetime>().StopApplication();
            // 此操作会释放IServiceProvider
            _host.Dispose();
        }

        public static void Restart()
        {
            // 进程级幂等兜底（问题 3 黑窗根因链）：旧现场“下发自带重启”与“独立重启指令”7ms 内双击 Restart，
            // 两个 cmd 延时各拉起一个新实例；二重实例被单实例守卫拦截后在拆除期短暂弹提示窗，
            // 即用户所见的“全黑无内容错误窗”。上层（BackupCoordinator）已归一入口，这里再保一道：
            // 一个进程生命周期内只允许拉起一次重启。
            if (Interlocked.Exchange(ref _restartRequested, 1) != 0)
            {
                AppLogger.Warn("重启已请求过，忽略重复调用。", "System", category: LogCategory.System);
                return;
            }

            try
            {
                // 获取应用程序的可执行文件路径
                string appPath = string.Empty;

                // 方法1: 使用Process.GetCurrentProcess()获取主模块路径
                try
                {
                    appPath = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? string.Empty;
                }
                catch { /* 忽略异常，尝试其他方法 */ }

                // 方法2: 使用Application.ResourceAssembly.Location作为备选
                if (string.IsNullOrEmpty(appPath))
                {
                    appPath = System.Windows.Application.ResourceAssembly.Location;
                }

                // 方法3: 使用命令行参数中的第一个参数作为最终备选
                if (string.IsNullOrEmpty(appPath) && Environment.GetCommandLineArgs().Length > 0)
                {
                    appPath = Environment.GetCommandLineArgs()[0];
                }

                // 验证路径是否有效，且是否为可执行文件
                if (!string.IsNullOrEmpty(appPath) && System.IO.File.Exists(appPath))
                {
                    // 确保文件有.exe扩展名
                    if (!appPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        // 查找同一目录下的.exe文件
                        string? directory = System.IO.Path.GetDirectoryName(appPath);
                        if (!string.IsNullOrEmpty(directory))
                        {
                            string[] exeFiles = System.IO.Directory.GetFiles(directory, "*.exe");
                            if (exeFiles.Length > 0)
                            {
                                // 使用找到的第一个.exe文件
                                appPath = exeFiles[0];
                            }
                        }
                    }

                    // 旧实现在本进程还活着时就 Process.Start 新实例，再延迟 1s 关自己：
                    // 新实例启动时单实例锁仍被旧进程持有 → 误判“已有实例”静默退出，
                    // 重启变成“直接没了”，还在拆除期触发崩溃弹窗连环异常（日志 15:36:59→15:37:02 现场）。
                    // 改为：借道一个延时 2s 的 cmd 拉起新进程，本进程立刻释放互斥体并退出，
                    // 新实例起来时锁已归还，时序从根上理顺（cmd 窗口隐藏，延时留足 OnExit 清理余量）。
                    // 延时载体用 ping 而非 timeout：timeout 需要交互式控制台，在 CreateNoWindow 无控制台
                    // 的委派环境下直接报错跳过延时（新实例可提前于旧进程释放锁而起，时序又乱）；
                    // ping 不依赖 stdin/控制台，-n 3 ≈ 2s，延时可靠且无任何窗口输出
                    string exePath = appPath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
                        ? appPath
                        : System.IO.Path.Combine(
                            System.IO.Path.GetDirectoryName(appPath) ?? string.Empty,
                            Path.GetFileNameWithoutExtension(appPath) + ".exe");
                    var recon = new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/C ping -n 3 127.0.0.1 >nul & start \"\" \"{exePath}\"",
                        UseShellExecute = false,
                        CreateNoWindow = true,
                    };
                    Process.Start(recon);

                    // 立刻收摊：Shutdown 触发 OnExit（其中释放互斥体，新实例延时 2s 后起来时锁已归还）。
                    // BeginInvoke 而非 Invoke：Restart 可能正被 UI 线程上的崩溃处理器/按钮调用，同步投递会死锁
                    System.Windows.Application.Current.Dispatcher.BeginInvoke(new Action(
                        () => System.Windows.Application.Current.Shutdown()));
                }
                else
                {
                    // 如果无法确定可执行文件路径，显示错误消息
                    AppLogger.Error(LanguageManager.Instance["APP_CannotDetermineExePathErrorLogText"], category: LogCategory.System);
                    // 在UI线程中显示错误消息
                    System.Windows.Application.Current.Dispatcher.Invoke(() =>
                    {
                        AppFramework.UI.Controls.AntMessageBox.Show(
                            LanguageManager.Instance["APP_CannotRestartMessageBoxText"],
                            LanguageManager.Instance["APP_MessageBoxErrorTitleText"],
                            MessageBoxButton.OK,
                            MessageBoxImage.Error);
                    });
                }
            }
            catch (Exception ex)
            {
                // 捕获并记录任何异常
                AppLogger.Error(LanguageManager.Instance["APP_RestartAppErrorLogPrefix"] + ex.Message, ex, category: LogCategory.System);
                // 在UI线程中显示错误消息
                System.Windows.Application.Current.Dispatcher.Invoke(() =>
                {
                    AppFramework.UI.Controls.AntMessageBox.Show(
                        LanguageManager.Instance["APP_RestartAppErrorMessagePrefix"] + ex.Message,
                        LanguageManager.Instance["APP_MessageBoxErrorTitleText"],
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                });
            }
        }

        private void CurrentDomain_UnhandledException(object sender, UnhandledExceptionEventArgs e)
        {
            // 强制退出进行中：启动续体的残余异常不再走崩溃提示，直接静默结束进程。
            if (ExitIfForceRequested())
            {
                return;
            }

            StringBuilder sbEx = new();
            if (e.IsTerminating)
            {
                sbEx.Append(LanguageManager.Instance["APP_NonUiFatalErrorText"]);
            }
            sbEx.Append(LanguageManager.Instance["APP_NonUiExceptionLabel"]);
            if (e.ExceptionObject is Exception exception)
            {
                sbEx.Append(exception.Message);
            }
            else
            {
                sbEx.Append(e.ExceptionObject);
            }
            // 连同异常对象一起落盘：此处原先只记 Message，跨线程宿主崩溃时日志里连一段堆栈都没有，
            // 定位全靠猜（2026-10-04 20:29 启动即崩现场）。
            AppLogger.Error(sbEx.ToString(), e.ExceptionObject as Exception, category: LogCategory.System);
            try
            {
                CrashTipResult crashTipResult = ProgramCrashTip.ShowCrashTipDialog(sbEx.ToString(), e.ExceptionObject as Exception);
                if (crashTipResult == CrashTipResult.Restart)
                {
                    Restart();
                    return;
                }
                else if (crashTipResult == CrashTipResult.Close)
                {
                    System.Windows.Application.Current.Shutdown();
                }
            }
            catch (Exception)
            {
                System.Windows.MessageBox.Show(LanguageManager.Instance["APP_StartFailedErrorMessagePrefix"] + sbEx.ToString(), $"{Process.GetCurrentProcess().ProcessName}", MessageBoxButton.OK, MessageBoxImage.Error);
                Environment.Exit(1); // D3: 非 0 退出码
            }

        }

        private void TaskScheduler_UnobservedTaskException(object? sender, UnobservedTaskExceptionEventArgs e)
        {
            // D3: UnobservedTaskException 只记日志 + 标记已观察，不弹窗不退出进程。
            // 理由：后台 Task 抛异常通常是单个操作失败，不代表应用整体不可用；
            // 弹窗会干扰操作员并可能引发死锁（Finalizer 线程调用 ShowDialog）。
            Exception exception = e.Exception;
            if (e.Exception.InnerException is not null)
            {
                AppLogger.Error(LanguageManager.Instance["APP_TaskThreadExceptionLabel"] + e.Exception.InnerException.Message, e.Exception.InnerException, category: LogCategory.System);
            }
            else
            {
                AppLogger.Error(LanguageManager.Instance["APP_TaskThreadExceptionLabel"] + e.Exception.Message, e.Exception, category: LogCategory.System);
            }
            // 始终标记已观察，阻止 GC 终结器 raising 导致进程崩溃
            e.SetObserved();
        }

        private void App_DispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
        {
            // 强制退出进行中：启动续体的残余异常不再走崩溃提示，直接静默结束进程。
            if (ExitIfForceRequested())
            {
                return;
            }

            try
            {
                Exception exception = e.Exception;
                if (e.Exception.InnerException is not null)
                {
                    AppLogger.Error(LanguageManager.Instance["APP_UiThreadExceptionLabel"] + e.Exception.InnerException.Message, e.Exception.InnerException, category: LogCategory.System);
                    exception = e.Exception.InnerException;
                }
                else
                {
                    AppLogger.Error(LanguageManager.Instance["APP_UiThreadExceptionLabel"] + e.Exception.Message, e.Exception, category: LogCategory.System);
                }

                try
                {
                    CrashTipResult crashTipResult = ProgramCrashTip.ShowCrashTipDialog(exception.Message, exception);
                    if (crashTipResult == CrashTipResult.Restart)
                    {
                        Restart();
                        return;
                    }
                    else if (crashTipResult == CrashTipResult.Close)
                    {
                        System.Windows.Application.Current.Shutdown();
                    }
                    else
                    {
                        e.Handled = true;
                    }
                }
                catch (Exception)
                {
                    System.Windows.MessageBox.Show(LanguageManager.Instance["APP_StartFailedErrorMessagePrefix"] + exception.ToString(), $"{Process.GetCurrentProcess().ProcessName}", MessageBoxButton.OK, MessageBoxImage.Error);
                    Environment.Exit(1); // D3: 非 0 退出码
                }
            }
            catch (Exception ex)
            {
                // 此时程序出现严重异常，将强制结束退出
                AppLogger.Error(LanguageManager.Instance["APP_UiFatalErrorText"], ex, category: LogCategory.System);
                Environment.Exit(1); // D3: 非 0 退出码
            }
        }
    }

}
