using System.Globalization;
using System.IO;
using System.Reflection;
using AppFramework.Core.Config.Model.Base;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.LogHelper;
using AppFramework.Core.LogHelper.Interface;
using AppFramework.Core.LogHelper.Model;
using AppFramework.Core.Share.ViewModels;
using AppFramework.Core.Themes;
using AppFramework.Core.Utils;
using AppFramework.Data.Processing.Tools.Python;
using AppFramework.Resources.StyleManager;
using AppFramework.Service.Persistence;
using AppFramework.UI.Controls;
using AppFramework.UI.Notifications;
using ReactiveUI;
using ReactiveUI.Primitives;

namespace AppFramework.ViewModels.Setting
{
    public class SoftwareSettingViewModel : ViewModelBase
    {
        private readonly IConfigManager _configManager;
        private readonly IAppLogger _logManager;
        private readonly IFontSizeManager _fontSizeManager;
        private readonly IThemeManager _themeManager;
        private readonly INotificationService _notification;

        private int _maxLogEntries = 1000;
        public int MaxLogEntries
        {
            get => _maxLogEntries;
            set
            {
                this.RaiseAndSetIfChanged(ref _maxLogEntries, value);
                _logManager.MaxLogEntries = value;
                SaveSettings();
            }
        }

        private bool _isAutoStart;
        public bool IsAutoStart
        {
            get => _isAutoStart;
            set
            {
                this.RaiseAndSetIfChanged(ref _isAutoStart, value);
                SaveSettings();
            }
        }

        private AppCloseEventType _closeEvent = AppCloseEventType.ShowCloseConfirmation;
        public AppCloseEventType CloseEvent
        {
            get => _closeEvent;
            set
            {
                this.RaiseAndSetIfChanged(ref _closeEvent, value);
                SaveSettings();
            }
        }

        private CultureInfo _culture = new("zh-CN");
        public CultureInfo Culture
        {
            get => _culture;
            set
            {
                if (value != null)
                {
                    this.RaiseAndSetIfChanged(ref _culture, value);
                    SaveSettings();
                    try
                    {
                        LanguageManager.Instance.ChangeLanguage(value);
                    }
                    catch (Exception)
                    {
                        // 忽略语言切换异常，仍然保存设置
                    }
                }
            }
        }

        private ThemeTypes _theme = ThemeTypes.BlueLight;
        public ThemeTypes Theme
        {
            get => _theme;
            set
            {
                this.RaiseAndSetIfChanged(ref _theme, value);
                SaveSettings();
                try
                {
                    _themeManager.ChangeTheme(value);
                }
                catch (Exception)
                {
                    // 忽略主题切换异常，仍然保存设置
                }
            }
        }

        private string _saveFilePath = string.Empty;
        /// <summary>
        /// 测试数据存盘根目录。配置里存的是可移植的 <c>%APPROOT%\Data\Payload</c> 形式，
        /// 这里显示展开后的绝对路径（方便人工定位/选目录）；保存时再用
        /// <see cref="AppPathPlaceholder.TryTokenize"/> 折回占位符，换机/换盘符不失效。
        /// </summary>
        public string SaveFilePath
        {
            get => _saveFilePath;
            set
            {
                this.RaiseAndSetIfChanged(ref _saveFilePath, value);
                SaveSettings();
            }
        }

        private string _historyDatabasePath = string.Empty;
        /// <summary>
        /// 历史记录数据库（SQLite）保存目录。真实写入 <see cref="ConnectionSettings.DatabaseConnectionString"/>（而非本页的 SoftwareSettings）：
        /// 改到新目录会连同库文件（含 -wal/-shm）一起搬过去、避免历史记录“消失”；新建的连接才用新地址，故需重启才完全生效。
        /// 默认落在 <c>{app}\Data\Database</c>（与系统盘/用户分离），此处展示的是占位符展开后的实际绝对路径。
        /// </summary>
        public string HistoryDatabasePath
        {
            get => _historyDatabasePath;
            set
            {
                if (string.Equals(_historyDatabasePath, value, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                this.RaiseAndSetIfChanged(ref _historyDatabasePath, value);
                ApplyDatabasePath(value);
            }
        }

        private bool _enableRealtimeSave;
        /// <summary>测试数据实时存盘（开启后测试结束按数据持久化节点输出写入保存路径）</summary>
        public bool EnableRealtimeSave
        {
            get => _enableRealtimeSave;
            set
            {
                this.RaiseAndSetIfChanged(ref _enableRealtimeSave, value);
                SaveSettings();
            }
        }

        private double _fontSizePercentage = 100;
        /// <summary>界面字体大小百分比（50%-500%）</summary>
        public double FontSizePercentage
        {
            get => _fontSizePercentage;
            set
            {
                this.RaiseAndSetIfChanged(ref _fontSizePercentage, value);
                _fontSizeManager.ChangeFontSize(value);
                SaveSettings();
            }
        }

        private int _correctionValidDays = 30;
        /// <summary>校正有效期天数（数据校正节点超过该天数未重新校正时提示过期）</summary>
        public int CorrectionValidDays
        {
            get => _correctionValidDays;
            set
            {
                this.RaiseAndSetIfChanged(ref _correctionValidDays, value);
                SaveSettings();
            }
        }

        private string _pythonPath = string.Empty;
        /// <summary>Python 解释器路径（拐点阈值分离 GMM 算子使用；为空走 Otsu）</summary>
        public string PythonPath
        {
            get => _pythonPath;
            set
            {
                this.RaiseAndSetIfChanged(ref _pythonPath, value);
                SaveSettings();
            }
        }

        private AppMessageChannelKind _messageChannel = AppMessageChannelKind.TopToast;
        /// <summary>
        /// 应用内提示通道。设完当场重设通道（与 Theme/FontSize 同一“改完即生效”口径），
        /// 不依赖配置文件 watcher（那个只能接住“外部改文件”，本程序主路径是页面上改）。
        /// </summary>
        public AppMessageChannelKind MessageChannel
        {
            get => _messageChannel;
            set
            {
                this.RaiseAndSetIfChanged(ref _messageChannel, value);
                AppMessage.ApplyChannel(value);
                SaveSettings();
            }
        }

        public List<LanguageInfo> AvailableLanguages { get; } = LanguageManager.GetLanguageInfos();
        public List<ThemeInfo> AvailableThemes { get; } = ThemeManager.GetThemeInfos();

        private bool _enableAnimations = true;
        /// <summary>
        /// 动画效果（低配机型可关）。改完当场生效（与 Theme/FontSize/MessageChannel 同一口径）：
        /// 代码动画与轻提示立即可到；样式库里的时长是解析期取值，由 App 订阅 MotionManager.EnabledChanged
        /// 原位重挂字典后，新解析的界面取新值（已画在屏幕上的元素保持原状）。
        /// </summary>
        public bool EnableAnimations
        {
            get => _enableAnimations;
            set
            {
                this.RaiseAndSetIfChanged(ref _enableAnimations, value);
                MotionManager.SetAnimationsEnabled(value);
                SaveSettings();
            }
        }

        private bool _enableUnlockDialogOnAlarm;
        /// <summary>
        /// 启用报警权限解锁弹窗：开启后，状态机产生的居中报警弹窗需输入拥有“解锁报警弹窗”权限的账号密码才能关闭；
        /// 关闭则退化为普通居中确认。由 <see cref="NotificationManager.PermissionUnlockAlert"/> 在弹窗时实时读取。
        /// 只管报警弹窗；设备调试危险操作的解锁另有 <see cref="EnableUnlockDialogOnOperation"/> 独立开关。
        /// </summary>
        public bool EnableUnlockDialogOnAlarm
        {
            get => _enableUnlockDialogOnAlarm;
            set
            {
                this.RaiseAndSetIfChanged(ref _enableUnlockDialogOnAlarm, value);
                SaveSettings();
            }
        }

        private bool _enableUnlockDialogOnOperation;
        /// <summary>
        /// 启用调试操作权限解锁弹窗：开启后，设备调试页的点动/轴复位/报警复位/模式屏蔽切换/零点设置等危险操作
        /// 执行前需输入拥有解锁权限的账号密码；关闭则直接放行（操作仍受页面权限控制）。
        /// 由 <see cref="NotificationManager.OperationUnlock"/> 在弹窗时实时读取，故为全站统一生效口——
        /// 任何走该门面的调试解锁弹窗都受本开关约束，新增调试页无需再各自接线。
        /// </summary>
        public bool EnableUnlockDialogOnOperation
        {
            get => _enableUnlockDialogOnOperation;
            set
            {
                this.RaiseAndSetIfChanged(ref _enableUnlockDialogOnOperation, value);
                SaveSettings();
            }
        }

        private int _operationUnlockGraceSeconds = 10;
        /// <summary>操作解锁免弹宽限秒数（解锁成功后该时间窗内同工位同类操作不再弹窗；0 = 每次都弹）</summary>
        public int OperationUnlockGraceSeconds
        {
            get => _operationUnlockGraceSeconds;
            set
            {
                this.RaiseAndSetIfChanged(ref _operationUnlockGraceSeconds, value);
                SaveSettings();
            }
        }

        private int _diskWarningThresholdMB = 2048;
        /// <summary>磁盘剩余空间告警阈值（MB）：历史库所在盘可用空间低于此值时告警；0 = 不监控</summary>
        public int DiskWarningThresholdMB
        {
            get => _diskWarningThresholdMB;
            set
            {
                this.RaiseAndSetIfChanged(ref _diskWarningThresholdMB, value);
                SaveSettings();
            }
        }

        private int _standbyPollIntervalMs = 100;
        /// <summary>待机轮询间隔毫秒（后台轮询各工位空闲状态的时间片；有效范围 [20, 5000]）</summary>
        public int StandbyPollIntervalMs
        {
            get => _standbyPollIntervalMs;
            set
            {
                this.RaiseAndSetIfChanged(ref _standbyPollIntervalMs, value);
                SaveSettings();
            }
        }

        private int _historyRetentionDays;
        /// <summary>历史数据保留天数（0 = 永不自动删除，&gt;0 = 保留天数）</summary>
        public int HistoryRetentionDays
        {
            get => _historyRetentionDays;
            set
            {
                this.RaiseAndSetIfChanged(ref _historyRetentionDays, value);
                SaveSettings();
            }
        }

        private int _operationLogRetentionDays;
        /// <summary>操作日志保留天数（0 = 永不自动删除，&gt;0 = 保留天数）</summary>
        public int OperationLogRetentionDays
        {
            get => _operationLogRetentionDays;
            set
            {
                this.RaiseAndSetIfChanged(ref _operationLogRetentionDays, value);
                SaveSettings();
            }
        }

        private bool _enableAutoCleanup;
        /// <summary>启用后台自动清理历史数据（默认关闭；K3 约束：默认不自动删除任何数据）</summary>
        public bool EnableAutoCleanup
        {
            get => _enableAutoCleanup;
            set
            {
                this.RaiseAndSetIfChanged(ref _enableAutoCleanup, value);
                SaveSettings();
            }
        }

        private AutoCleanupMode _autoCleanupMode = AutoCleanupMode.Suggest;
        /// <summary>自动清理模式（Suggest = 建议+待人工确认；Auto = 低峰期自动执行）</summary>
        public AutoCleanupMode AutoCleanupMode
        {
            get => _autoCleanupMode;
            set
            {
                this.RaiseAndSetIfChanged(ref _autoCleanupMode, value);
                SaveSettings();
            }
        }

        private bool _enableRetestLimit;
        /// <summary>启用重测限制闸口（扫码校验：本地码规则通过后、在线校验之前判定；默认关闭）</summary>
        public bool EnableRetestLimit
        {
            get => _enableRetestLimit;
            set
            {
                this.RaiseAndSetIfChanged(ref _enableRetestLimit, value);
                SaveSettings();
            }
        }

        private int _retestLimitCount = 1;
        /// <summary>重测限制次数（从 1 开始；窗口内已达该次数即拒绝启动测试）</summary>
        public int RetestLimitCount
        {
            get => _retestLimitCount;
            set
            {
                this.RaiseAndSetIfChanged(ref _retestLimitCount, value);
                SaveSettings();
            }
        }

        private int _retestLimitHours = 24;
        /// <summary>重测限制时间窗（小时；1~8760，默认 24）</summary>
        public int RetestLimitHours
        {
            get => _retestLimitHours;
            set
            {
                this.RaiseAndSetIfChanged(ref _retestLimitHours, value);
                SaveSettings();
            }
        }

        private RetestLimitMode _retestLimitMode = RetestLimitMode.All;
        /// <summary>重测限制模式（全部 / 仅合格 / 仅不合格 / 最新不合格）</summary>
        public RetestLimitMode RetestLimitMode
        {
            get => _retestLimitMode;
            set
            {
                this.RaiseAndSetIfChanged(ref _retestLimitMode, value);
                SaveSettings();
            }
        }

        public ReactiveCommand<RxVoid, RxVoid> SelectFolderCommand { get; }

        public ReactiveCommand<RxVoid, RxVoid> SelectDatabaseFolderCommand { get; }

        public ReactiveCommand<RxVoid, RxVoid> SelectPythonPathCommand { get; }

        public ReactiveCommand<RxVoid, RxVoid> AutoDetectPythonCommand { get; }

        private SaveButtonState _pythonDetectButtonState = SaveButtonState.Default;
        /// <summary>Python 自动检测按钮状态（Saving 显示加载圈，成功/失败后自动复位）</summary>
        public SaveButtonState PythonDetectButtonState
        {
            get => _pythonDetectButtonState;
            set => this.RaiseAndSetIfChanged(ref _pythonDetectButtonState, value);
        }

        public SoftwareSettingViewModel(IConfigManager configManager, IAppLogger logManager, IFontSizeManager fontSizeManager, IThemeManager themeManager, INotificationService notification)
        {
            _configManager = configManager;
            _logManager = logManager;
            _fontSizeManager = fontSizeManager;
            _themeManager = themeManager;
            _notification = notification;
            LoadSettings();

            // 初始化选择文件夹命令
            SelectFolderCommand = ReactiveCommand.Create(SelectFolder);

            // 历史记录数据库保存位置（写 ConnectionSettings、携库文件搬迁）
            SelectDatabaseFolderCommand = ReactiveCommand.Create(SelectDatabaseFolder);

            // Python 路径：手动选择 / 自动检测（检测起子进程耗时，异步执行防卡 UI）
            SelectPythonPathCommand = ReactiveCommand.Create(SelectPythonPath);
            AutoDetectPythonCommand = ReactiveCommand.CreateFromTask(AutoDetectPythonAsync);

            // 语言发生外部切换时，同步Culture到当前语言
            LanguageChanged.Subscribe(_ =>
                // 直接更新字段并通知，避免重复调用ChangeLanguage
                this.RaiseAndSetIfChanged(ref _culture, LanguageManager.CurrentCulture, nameof(Culture)));

            // 主题在其他地方切换时，同步Theme到当前主题
            _themeManager.ThemeChanged += () =>
            {
                this.RaiseAndSetIfChanged(ref _theme, _themeManager.NowThemeModel.ThemeType, nameof(Theme));
            };
        }

        private void LoadSettings()
        {
            var settings = _configManager.Get<SoftwareSettings>();
            _maxLogEntries = settings.MaxLogEntries;
            _logManager.MaxLogEntries = _maxLogEntries;
            _isAutoStart = settings.IsAutoStart;
            _closeEvent = settings.CloseEvent;
            _culture = settings.Culture ?? new CultureInfo("zh-CN");
            _theme = settings.Theme;
            _saveFilePath = AppPathPlaceholder.Resolve(settings.SaveFilePath);
            _historyDatabasePath = ResolveDatabaseDirectory(_configManager.Get<ConnectionSettings>());
            _enableRealtimeSave = settings.EnableRealtimeSave;
            _fontSizePercentage = settings.FontSizePercentage;
            _correctionValidDays = settings.CorrectionValidDays;
            _pythonPath = settings.PythonPath;
            _messageChannel = settings.MessageChannel;
            _enableAnimations = settings.EnableAnimations;
            _enableUnlockDialogOnAlarm = settings.EnableUnlockDialogOnAlarm;
            _enableUnlockDialogOnOperation = settings.EnableUnlockDialogOnOperation;
            _operationUnlockGraceSeconds = settings.OperationUnlockGraceSeconds;
            _diskWarningThresholdMB = settings.DiskWarningThresholdMB;
            _standbyPollIntervalMs = settings.StandbyPollIntervalMs;
            _historyRetentionDays = settings.HistoryRetentionDays;
            _operationLogRetentionDays = settings.OperationLogRetentionDays;
            _enableAutoCleanup = settings.EnableAutoCleanup;
            _autoCleanupMode = settings.AutoCleanupMode;
            _enableRetestLimit = settings.EnableRetestLimit;
            _retestLimitCount = settings.RetestLimitCount;
            _retestLimitHours = settings.RetestLimitHours;
            _retestLimitMode = settings.RetestLimitMode;
            // 重进本页时让开关与实际生效值对齐（值未变时 SetAnimationsEnabled 不会重挂字典）
            MotionManager.SetAnimationsEnabled(_enableAnimations);
        }

        private void SaveSettings()
        {
            var settings = _configManager.Get<SoftwareSettings>();
            if (!settings.IsAutoStart.Equals(_isAutoStart))
            {
                UpdateAutoStart(_isAutoStart);
            }
            settings.IsAutoStart = _isAutoStart;
            settings.MaxLogEntries = _maxLogEntries;
            settings.CloseEvent = _closeEvent;
            settings.Culture = _culture;
            settings.Theme = _theme;
            // 落盘时折回 %APPROOT%\... （存储在应用根下时）：配置因此换机、换安装盘符都不失效
            settings.SaveFilePath = AppPathPlaceholder.TryTokenize(_saveFilePath);
            settings.EnableRealtimeSave = _enableRealtimeSave;
            settings.FontSizePercentage = _fontSizePercentage;
            settings.CorrectionValidDays = _correctionValidDays;
            settings.PythonPath = _pythonPath;
            settings.MessageChannel = _messageChannel;
            settings.EnableAnimations = _enableAnimations;
            settings.EnableUnlockDialogOnAlarm = _enableUnlockDialogOnAlarm;
            settings.EnableUnlockDialogOnOperation = _enableUnlockDialogOnOperation;
            settings.OperationUnlockGraceSeconds = _operationUnlockGraceSeconds;
            settings.DiskWarningThresholdMB = _diskWarningThresholdMB;
            settings.StandbyPollIntervalMs = _standbyPollIntervalMs;
            settings.HistoryRetentionDays = _historyRetentionDays;
            settings.OperationLogRetentionDays = _operationLogRetentionDays;
            settings.EnableAutoCleanup = _enableAutoCleanup;
            settings.AutoCleanupMode = _autoCleanupMode;
            settings.EnableRetestLimit = _enableRetestLimit;
            settings.RetestLimitCount = _retestLimitCount;
            settings.RetestLimitHours = _retestLimitHours;
            settings.RetestLimitMode = _retestLimitMode;

            try
            {
                _configManager.Set(settings);
            }
            catch (Exception ex)
            {
                // 设置落盘失败→ 右下角粘滞卡片（非阻塞、不自动关闭），不阻断页面其他操作
                AppLogger.Error($"保存软件设置失败：{ex.Message}", ex, "Setting", category: LogCategory.Config);
                FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
                _notification.RaiseCard(
                    key: "SAVE|SETTING",
                    level: AppMessageLevel.Error,
                    title: LanguageManager.Instance["ALM_Card_FileSaveFailed_Title"],
                    message: LanguageManager.Instance["ALM_Card_SettingSaveFailed"]
                        + FileSaveExceptionClassifier.LocalizedMessage(kind),
                    ack: true,
                    sticky: true);
            }
        }

        private void UpdateAutoStart(bool enable)
        {
            try
            {
                // 获取当前用户的启动文件夹路径
                string startupFolder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                var appName = Assembly.GetEntryAssembly()?.GetName().Name ?? "AppFramework";
                var shortcutPath = Path.Combine(startupFolder, $"{appName}.lnk");
                var exePath = Environment.ProcessPath ?? Assembly.GetEntryAssembly()?.Location ?? string.Empty;

                if (string.IsNullOrWhiteSpace(exePath))
                {
                    return;
                }

                if (enable)
                {
                    // 创建快捷方式
                    CreateShortcut(shortcutPath, exePath, appName);
                    _logManager?.Info(LanguageManager.Instance["SSV_AutoStartEnabledLogText"], "System");
                }
                else
                {
                    // 删除快捷方式
                    if (File.Exists(shortcutPath))
                    {
                        File.Delete(shortcutPath);
                    }
                    _logManager?.Info(LanguageManager.Instance["SSV_AutoStartDisabledLogText"], "System");
                }
            }
            catch (Exception ex)
            {
                _logManager?.Error(LanguageManager.Instance["SSV_SetAutoStartFailedLogPrefix"] + ex.Message, ex, "System");
            }
        }

        private void CreateShortcut(string shortcutPath, string targetPath, string description)
        {
            try
            {
                // 使用Windows Script Host创建快捷方式
                Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null)
                {
                    _logManager?.Error(LanguageManager.Instance["SSV_FailedToCreateShortcutCannotFindWScriptShellType"], "System");
                    return;
                }

                object? shell = Activator.CreateInstance(shellType);
                if (shell == null)
                {
                    _logManager?.Error(LanguageManager.Instance["SSV_FailedToCreateShortcutCannotInstantiateWScriptShell"], "System");
                    return;
                }

                try
                {
                    object? shortcut = shellType.InvokeMember("CreateShortcut",
                        BindingFlags.InvokeMethod, null, shell, [shortcutPath]);
                    if (shortcut == null)
                    {
                        _logManager?.Error(LanguageManager.Instance["SSV_FailedToCreateShortcutCreateShortcutMethodFailed"], "System");
                        return;
                    }

                    Type shortcutType = shortcut.GetType();

                    // 设置目标路径
                    shortcutType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, shortcut, [targetPath]);
                    // 设置描述
                    shortcutType.InvokeMember("Description", BindingFlags.SetProperty, null, shortcut, [description]);
                    // 保存快捷方式
                    shortcutType.InvokeMember("Save", BindingFlags.InvokeMethod, null, shortcut, null);
                }
                finally
                {
                    // 释放COM对象
                    if (shell != null)
                    {
                        System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
                    }
                }
            }
            catch (Exception ex)
            {
                _logManager?.Error(LanguageManager.Instance["SSV_ExceptionWhenCreatingShortcutPrefix"] + ex.Message, ex, "System");
                throw; // 重新抛出异常，让上层处理
            }
        }

        private void SelectFolder()
        {
            try
            {
                var dialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = LanguageManager.Instance["SSV_SelectSaveFolderDialogTitle"] ?? "选择保存文件夹",
                    SelectedPath = string.IsNullOrEmpty(SaveFilePath) ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : SaveFilePath,
                    ShowNewFolderButton = true
                };

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                {
                    // 获取选择的文件夹路径
                    string selectedFolder = dialog.SelectedPath;
                    if (!string.IsNullOrEmpty(selectedFolder))
                    {
                        SaveFilePath = selectedFolder;
                        _logManager?.Info($"保存文件夹路径已设置为: {SaveFilePath}", "System");
                    }
                }
            }
            catch (Exception ex)
            {
                _logManager?.Error($"选择保存文件夹路径时出错: {ex.Message}", ex, "System");
            }
        }

        /// <summary>选择历史记录数据库保存目录（与选保存文件夹同一交互，选定后由 <see cref="HistoryDatabasePath"/> setter 落配置并搬文件）。</summary>
        private void SelectDatabaseFolder()
        {
            try
            {
                var dialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = LanguageManager.Instance["SSV_DatabasePathDialogTitle"] ?? "选择历史记录数据库位置",
                    SelectedPath = string.IsNullOrEmpty(_historyDatabasePath)
                        ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
                        : _historyDatabasePath,
                    ShowNewFolderButton = true
                };

                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK
                    && !string.IsNullOrEmpty(dialog.SelectedPath))
                {
                    HistoryDatabasePath = dialog.SelectedPath;
                }
            }
            catch (Exception ex)
            {
                _logManager?.Error($"选择历史记录数据库位置时出错: {ex.Message}", ex, "System");
            }
        }

        /// <summary>从连接设置解析出历史记录库当前所在目录（占位符已展开为绝对路径）；无数据源时回退到统一默认目录。</summary>
        private static string ResolveDatabaseDirectory(ConnectionSettings settings)
        {
            if (settings.DatabaseType != DatabaseType.Sqlite)
            {
                return string.Empty;
            }
            string? dataSource = AppPathPlaceholder.GetDataSource(settings.DatabaseConnectionString);
            string? directory = string.IsNullOrWhiteSpace(dataSource) ? null : Path.GetDirectoryName(dataSource);
            // 无连接串/取不出目录：回退显示统一默认 {app}\Data\Database（而不是空白输入框）
            return string.IsNullOrWhiteSpace(directory) ? AppPathPlaceholder.DefaultDatabaseDirectory : directory;
        }

        /// <summary>
        /// 应用新的历史记录库目录：先把旧库文件（含 -wal/-shm）搬到新目录，再把 ConnectionSettings 连接串写成（尽量占位化的）新地址并落盘。
        /// 因新建 DbContext 才读新配置，弹一张需重启生效的提示（失败不阻断，仅记录）。
        /// </summary>
        private void ApplyDatabasePath(string newDirectory)
        {
            if (string.IsNullOrWhiteSpace(newDirectory))
            {
                return;
            }

            try
            {
                var conn = _configManager.Get<ConnectionSettings>();
                if (conn.DatabaseType != DatabaseType.Sqlite)
                {
                    // 非 SQLite 目标不支持“选目录”语义（已有连接串由连接设置页管），回退显示值、不改配置
                    _historyDatabasePath = ResolveDatabaseDirectory(conn);
                    this.RaisePropertyChanged(nameof(HistoryDatabasePath));
                    return;
                }

                string? oldDataSource = AppPathPlaceholder.GetDataSource(conn.DatabaseConnectionString);
                string newDataSource = Path.Combine(newDirectory, AppPathPlaceholder.DefaultDatabaseFileName);

                if (!string.IsNullOrEmpty(oldDataSource)
                    && string.Equals(Path.GetFullPath(oldDataSource), Path.GetFullPath(newDataSource), StringComparison.OrdinalIgnoreCase))
                {
                    return; // 目标未变
                }

                // 先搬库文件（目标已存同名库则不覆盖，仅改地址；历史旧数据仍留在原位）
                bool moved = !string.IsNullOrEmpty(oldDataSource)
                    && HistoryDatabaseMigrator.MoveDatabaseFiles(oldDataSource!, newDataSource);

                conn.DatabaseConnectionString = AppPathPlaceholder.BuildSqliteConnectionString(newDirectory);
                _configManager.Set(conn);

                _logManager?.Info($"历史记录数据库保存位置已设置为: {newDirectory}（文件搬迁：{(moved ? "完成" : "无需/未搬")}）", "Setting");
                _notification.RaiseCard(
                    key: "INFO|DBPATH",
                    level: AppMessageLevel.Info,
                    title: LanguageManager.Instance["SSV_DatabasePathRestartTitle"] ?? "历史记录数据库位置已保存",
                    message: LanguageManager.Instance["SSV_DatabasePathRestartHint"] ?? "新位置将在重启应用后完全生效。",
                    ack: true,
                    sticky: false);
            }
            catch (Exception ex)
            {
                AppLogger.Error($"设置历史记录数据库位置失败：{ex.Message}", ex, "Setting", category: LogCategory.Config);
                FileSaveFailureKind kind = FileSaveExceptionClassifier.Classify(ex);
                _notification.RaiseCard(
                    key: "SAVE|DBPATH",
                    level: AppMessageLevel.Error,
                    title: LanguageManager.Instance["ALM_Card_FileSaveFailed_Title"],
                    message: LanguageManager.Instance["SSV_DatabasePathSaveFailed"] + FileSaveExceptionClassifier.LocalizedMessage(kind),
                    ack: true,
                    sticky: true);
                // 失败回退显示值为当前真实生效目录，避免 UI 与实际不一致
                _historyDatabasePath = ResolveDatabaseDirectory(_configManager.Get<ConnectionSettings>());
                this.RaisePropertyChanged(nameof(HistoryDatabasePath));
            }
        }

        /// <summary>手动选择 python.exe（初始目录 C:\，过滤 python.exe）。</summary>
        private void SelectPythonPath()
        {
            try
            {
                Microsoft.Win32.OpenFileDialog dialog = new()
                {
                    Title = LanguageManager.Instance["SSV_PythonSelect"] ?? "选择 Python 路径",
                    InitialDirectory = @"C:\",
                    Filter = "python.exe (python.exe)|python.exe|*.exe|*.exe",
                    FileName = "python.exe"
                };

                if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FileName))
                {
                    PythonPath = dialog.FileName;
                    _logManager?.Info($"Python 路径已设置为: {PythonPath}", "System");
                    NotifyPythonPathSet();
                }
            }
            catch (Exception ex)
            {
                _logManager?.Error($"选择 Python 路径时出错: {ex.Message}", ex, "System");
            }
        }

        /// <summary>
        /// 自动检测 Python：py.exe → PATH → 注册表 → 常见目录，首个可执行且 --version 成功者为准。
        /// 每个候选都要起子进程探活（各自秒级超时），同步执行会卡住 UI，
        /// 故检测移后台线程执行，按钮经 <see cref="PythonDetectButtonState"/> 显示加载圈。
        /// </summary>
        private async Task AutoDetectPythonAsync()
        {
            PythonDetectButtonState = SaveButtonState.Saving;
            try
            {
                // 子进程探活 + sklearn 检测均在后台完成，完成后回 UI 线程落结果
                (string? found, bool sklearnOk) = await Task.Run(() =>
                {
                    // 探测口径与启动自检共用 PythonPathDetector（候选枚举 + 逐个 --version 探活）
                    string? hit = PythonPathDetector.Detect();
                    return (hit, hit is not null && PythonPathDetector.IsSklearnAvailable(hit));
                }).ConfigureAwait(true);

                if (found is null)
                {
                    PythonDetectButtonState = SaveButtonState.Failed;
                    _notification.Warning(LanguageManager.Instance["SSV_PythonNotFound"] ?? "未检测到可用的 Python 解释器");
                    return;
                }

                PythonPath = found;
                _logManager?.Info($"自动检测 Python 路径成功: {found}", "System");
                PythonDetectButtonState = SaveButtonState.Success;
                NotifyPythonPathSet();
                if (!sklearnOk)
                {
                    _notification.Warning(LanguageManager.Instance["SSV_PythonSklearnMissing"] ?? "未检测到 scikit-learn，请执行 pip install scikit-learn");
                }
            }
            catch (Exception ex)
            {
                PythonDetectButtonState = SaveButtonState.Failed;
                _logManager?.Error($"自动检测 Python 路径失败: {ex.Message}", ex, "System");
            }
        }

        /// <summary>路径设置后提示 sklearn 依赖是否就绪（缺失时提醒 pip 安装，不阻断）。</summary>
        private void NotifyPythonPathSet()
        {
            _notification.Success(LanguageManager.Instance["SSV_PythonDetected"] ?? "Python 路径已设置");
        }
    }
}
