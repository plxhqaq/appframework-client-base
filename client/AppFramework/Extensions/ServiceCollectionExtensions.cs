using AppFramework.Core.Config.Extensions;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.Model;
using AppFramework.Core.Themes;
using AppFramework.Extensions;
using AppFramework.Resources.StyleManager;
using AppFramework.Service.Documents.Extensions;
using AppFramework.Service.Login.Extensions;
using AppFramework.Services;
using AppFramework.Services.Backup;
using AppFramework.UI.Notifications;
using AppFramework.View.Archive;
using AppFramework.View.DataManagement;
using AppFramework.View.Device;
using AppFramework.View.History;
using AppFramework.View.Home;
using AppFramework.View.Logging;
using AppFramework.View.Setting;
using AppFramework.View.SysUser;
using AppFramework.ViewModels;
using AppFramework.ViewModels.Archive;
using AppFramework.ViewModels.DataManagement;
using AppFramework.ViewModels.Device;
using AppFramework.ViewModels.History;
using AppFramework.ViewModels.Home;
using AppFramework.ViewModels.Logging;
using AppFramework.ViewModels.Setting;
using AppFramework.ViewModels.SysUser;
#if DEBUG
using AppFramework.View.Samples;
#endif
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Extensions
{
    public static class ServiceCollectionExtensions
    {
        public static IServiceCollection AddConfigManager(this IServiceCollection services, out IConfigManager? configManager)
        {
            services.AddConfigManager(null, out IConfigManager config);
            var cultureInfo = config.Get<SoftwareSettings>()?.Culture ?? new System.Globalization.CultureInfo("zh-CN");
            LanguageManager.Instance.ChangeLanguage(cultureInfo);
            configManager = config;
            return services;
        }

        public static IServiceCollection AddViewModel(this IServiceCollection services)
        {
            services.AddSingleton<SysSharedResources>();
            services.AddSingleton<IPermissionService, PermissionService>();
            // G7-3：导航视图解析服务——把按 Type 的服务定位收敛到此基础设施类，业务 VM 不再直触全局容器
            services.AddSingleton<INavigationService, NavigationService>();
            // G7-7：工位主页 VM 工厂——把 StationViewModel 的构造（含模块自定义页回退）收敛到容器托管的单一工厂，
            // HomeViewModel 不再自持各服务字段手工拼装工位页
            services.AddSingleton<IStationViewModelFactory, StationViewModelFactory>();
            // G7-4：静态字体门面可替换化——注册与静态门面同一进程级实例（保持 XAML 绑定源同一对象、行为中性），
            // 消费方经构造函数注入 IFontSizeManager，单测可注入假实现
            services.AddSingleton<IFontSizeManager>(_ => FontSizeManager.Instance);
            // G7-4：静态主题门面可替换化——同样注册与静态门面同一进程级实例（换肤改写 Application.Resources 皮肤槽位、
            // ThemeChanged 广播需单一事实源），消费方经构造函数注入 IThemeManager，单测可注入假实现
            services.AddSingleton<IThemeManager>(_ => ThemeManager.Instance);
            // G7-4：轻提示静态门面可替换化——转发到 AppMessage 的实例门面（状态单点在静态侧，无多实例风险），
            // 消费方 VM 经构造函数注入 INotificationService，单测可注入假实现断言提示；后续切片再纳卡片/居中/解锁
            services.AddSingleton<INotificationService, NotificationService>();
            // ST-10 登录服务层（单次密钥登录/登录迁移），依赖上面的 SysSharedResources 与已注册的 ISysUserService
            services.AddLoginService();

            // ST-13 备份协调层：需 IServerGateway/BackupClient（AddServerGateway 已先注册）、
            // IProfileManager、IStationOrchestrator、IOperationLogService（AddLoginService 已注册）——均在容器构建前齐备
            services.AddSingleton<IBackupCoordinator, BackupCoordinator>();

            // ST-14 文档本地副本与增量同步（已下沉到 AppFramework.Service/Documents）：
            // 需 DocumentClient（AddServerGateway 已先注册）；构造时会释放内置种子文档到配置目录 ClientDocs/，
            // 故只在首次用到文档页/自动同步时才解析
            services.AddClientDocuments();

            // W3 发布推送接收：需 IServerGateway + UpdateClient（AddServerGateway 已先注册），Start 挂订阅
            services.AddSingleton<AppFramework.Services.Updates.ReleasePushService>();

            // 注册View（模块自有页由各自 RegisterServices 登记，见 TestModules 清单）
            services.AddSingleton<MainWindow>();
            services.AddSingleton<ArchiveSettingView>();
            services.AddSingleton<DataStatisticsView>();
            services.AddSingleton<RecordQueryView>();
            services.AddSingleton<DeviceHomeView>();
            services.AddSingleton<HomeView>();
            services.AddSingleton<DataManagementView>();
            services.AddSingleton<ConnectionSettingView>();
            services.AddSingleton<ExternalIntegrationSettingsView>();
            services.AddSingleton<HardwareSettingView>();
            services.AddSingleton<SoftwareSettingView>();
            // 宿主统一设备调试页（单入口同屏聚合全部工位卡片；卡片由各模块描述符贡献）
            services.AddSingleton<DeviceDebugView>();
            // ST-12 版本与更新页（应用信息/检查更新/版本分支切换），入口在状态栏应用信息卡片
            services.AddSingleton<VersionUpdateView>();
            // ST-13 配置与档案备份页（上传 config/档案 + 历史恢复），入口在“设置”侧栏分组
            services.AddSingleton<BackupView>();
            // ST-14 客户端文档页（本地副本 + 服务端清单 + 阅读窗入口），入口在“云服务”侧栏分组
            services.AddSingleton<DocumentsView>();
#if DEBUG
            // UI 组合组件样例页：仅调试构建注册，正式包不暴露
            services.AddSingleton<UiComponentSampleView>();
#endif
            // ST-14 文档阅读窗（从文档页右侧内嵌阅读区独立出来的非模态单实例窗）：
            // 窗按次新开（AddTransient，靠 DocumentReaderLauncher 做单实例复用），VM 进程级单例——
            // 启动器把同一个 VM 挂到复用的窗口上，页签/列表归页面 VM、正文/标题/遮罩归本 VM
            services.AddTransient<DocumentReaderWindow>();
            services.AddSingleton<DocumentReaderViewModel>();
            services.AddTransient<LoginView>();
            services.AddSingleton<UserLoginSettingView>();
            services.AddSingleton<LoginSettingView>();
            services.AddTransient<LogswitchView>();
            services.AddSingleton<UserManagementView>();
            services.AddSingleton<RoleManagementView>();
            services.AddSingleton<UserInfoView>();
            services.AddTransient<LoginUserInfoView>();
            services.AddTransient<AvatarSettingsView>();
            // 档案数据链编辑器弹窗（每次新开实例，避免脏状态与 DataContext 复用错乱）
            services.AddTransient<RangeEditorWindow>();
            // 历史日志查询窗（非模态、单实例复用）：VM 逐次新建，避免上一份筛选条件/结果残留
            services.AddTransient<HistoryLogViewModel>();
            services.AddTransient<HistoryLogWindow>();
            services.AddTransient<ExpressionEditorWindow>();
            services.AddTransient<NodeEditorWindow>();
            services.AddTransient<GraphCreationWizardWindow>();
            // 全局测试预览窗（非模态、单实例复用）：VM 每次新建，避免上一份结果与导出参数残留
            services.AddTransient<GraphPreviewWindow>();
            // 统一命名色板：颜色选择器弹窗与色板编辑窗（均由启动器按次新开模态窗）
            services.AddTransient<ColorPickerWindow>();
            services.AddTransient<ColorPaletteEditorWindow>();
            // 注册ViewModel
            services.AddSingleton<HardwareStatusViewModel>();
            services.AddSingleton<MainViewModel>();
            services.AddSingleton<ArchiveSettingViewModel>();
            services.AddSingleton<DataStatisticsViewModel>();
            services.AddSingleton<RecordQueryViewModel>();
            services.AddSingleton<DeviceHomeViewModel>();
            services.AddSingleton<HomeViewModel>();
            services.AddSingleton<DataManagementViewModel>();
            services.AddSingleton<ConnectionSettingViewModel>();
            services.AddSingleton<ExternalIntegrationSettingsViewModel>();
            services.AddSingleton<HardwareSettingViewModel>();
            services.AddSingleton<SoftwareSettingViewModel>();
            // 宿主统一设备调试页 ViewModel
            services.AddSingleton<DeviceDebugViewModel>();
            services.AddSingleton<VersionUpdateViewModel>();
            services.AddSingleton<BackupViewModel>();
            services.AddSingleton<DocumentsViewModel>();
            services.AddTransient<LoginViewModel>();
            services.AddSingleton<UserLoginSettingViewModel>();
            services.AddSingleton<LoginSettingViewModel>();
            services.AddSingleton<UserManagementViewModel>();
            services.AddSingleton<RoleManagementViewModel>();
            services.AddSingleton<UserInfoViewModel>();
            services.AddTransient<AvatarSettingsViewModel>();
            return services;
        }
    }
}
