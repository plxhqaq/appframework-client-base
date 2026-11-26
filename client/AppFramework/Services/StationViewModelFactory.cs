using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.Model;
using AppFramework.Module;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.UI.Notifications;
using AppFramework.ViewModels.Home;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Services;

/// <summary>
/// <see cref="IStationViewModelFactory"/> 的容器托管实现（G7-7 生命周期主体）：
/// 工位主页所需的各项服务经构造函数注入，工位实体/运行时在 <see cref="Create"/> 调用时传入。
/// 上传组装器/调度器仍按可选方式从容器解析（未注册时传 null，上传旁路自动跳过）——语义与改造前 <c>HomeViewModel</c> 内手工构造完全一致。
/// </summary>
public sealed class StationViewModelFactory : IStationViewModelFactory
{
    private readonly IProfileManager _profileManager;
    private readonly IConfigManager _configManager;
    private readonly ITestResultPersistenceService _persistenceService;
    private readonly IScanManager _scanManager;
    private readonly IServiceProvider _services;
    private readonly INotificationService _notification;
    private readonly SysSharedResources _sysSharedResources;

    public StationViewModelFactory(
        IProfileManager profileManager,
        IConfigManager configManager,
        ITestResultPersistenceService persistenceService,
        IScanManager scanManager,
        IServiceProvider services,
        INotificationService notification,
        SysSharedResources sysSharedResources)
    {
        _profileManager = profileManager ?? throw new ArgumentNullException(nameof(profileManager));
        _configManager = configManager ?? throw new ArgumentNullException(nameof(configManager));
        _persistenceService = persistenceService ?? throw new ArgumentNullException(nameof(persistenceService));
        _scanManager = scanManager ?? throw new ArgumentNullException(nameof(scanManager));
        _services = services ?? throw new ArgumentNullException(nameof(services));
        _notification = notification ?? throw new ArgumentNullException(nameof(notification));
        _sysSharedResources = sysSharedResources ?? throw new ArgumentNullException(nameof(sysSharedResources));
    }

    /// <inheritdoc />
    public object Create(IStationRuntime context, ITestModuleDescriptor? module)
    {
        // 混合策略：模块自定义主页优先（复合工位），null 则回退宿主共享默认页
        object? customPage = module?.CreateStationViewModel(context, _services);
        return customPage ?? new StationViewModel(
            context,
            _profileManager,
            _configManager,
            _persistenceService,
            _scanManager,
            _notification,
            _sysSharedResources,
            // 阶段 E（E4）：从容器解析上传组装器/调度器（未注册时为 null，上传旁路自动跳过）
            // 需求2：上传编排解析器同为可选（未注册/模块无贡献 → 全量上传）
            _services.GetService<ResultUploadPayloadAssembler>(),
            _services.GetService<ResultUploadDispatcher>(),
            _services.GetService<UploadPlanProvider>(),
            // 主页顶部实时通道读数卡：模块按需贡献（扭力/虚位），null = 不显示卡片
            module?.CreateStationChannelReadout(context, _services));
    }
}
