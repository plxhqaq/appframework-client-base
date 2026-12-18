// ============================================================================
//  文件：InternalResistanceModuleDescriptor.cs
//  说明：内腔电阻测试模块描述符（宿主注册契约）。向宿主声明：
//        - 标识/显示名/硬件能力（无采集器；PLC 限基恩士 MC；仪器限 TH2518A-30；
//          扫码枪不限制——本模块条码来自 PLC 条码区或主页手动输入，不使用扫码管理器）；
//        - 档案段类型（InternalResistanceProfileSection）与 DI 注册（AddInternalResistanceSystem）；
//        - 工位服务注册段（把工位上下文登记为每工位 DI 容器的 Scoped 服务）
//          与工位运行时创建（经该容器解析上下文并装配状态机）；
//        - 无数据链数据源、无落库/上传贡献（结果由模块内子站执行器合成，通道发全量）；
//        - UI 贡献：双子站结果卡片主页、设备调试卡片（仪器命令交互）、档案段编辑器、
//          工位设置面板（条码长度/子站列表）。
// ============================================================================

using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.InternalResistance.Extensions;
using AppFramework.Module.InternalResistance.Models;
using AppFramework.Module.InternalResistance.Protocol;
using AppFramework.Module.InternalResistance.Setting;
using AppFramework.Module.InternalResistance.Testing;
using AppFramework.Module.InternalResistance.UI.ViewModels;
using AppFramework.Module.InternalResistance.UI.Views;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.InternalResistance.UI;

/// <summary>
/// 内腔电阻测试模块描述符。<see cref="ModuleId"/> 与 <see cref="InternalResistanceContext.ModuleIdValue"/> 一致，
/// 作为档案分区与工位模块绑定的稳定键。Order=3 排在 TorqueTest=0、VirtualPosition=1、HipotTest=2 之后，默认模块不变。
/// </summary>
[TestModule(InternalResistanceContext.ModuleIdValue, Order = 3)]
public sealed class InternalResistanceModuleDescriptor : ITestModuleDescriptor
{
    /// <inheritdoc />
    public string ModuleId => InternalResistanceContext.ModuleIdValue;

    /// <inheritdoc />
    public string DisplayNameKey => "MOD_InternalResistance";

    /// <inheritdoc />
    public ModuleCapabilities Capabilities { get; } = new()
    {
        // 内腔电阻为仪器 + PLC 自动化测试：不使用采集器通道（空集合=无可选采集器）；
        // PLC 限基恩士 MC（整字握手 + 条码区）；仪器限 TH2518A-30；扫码枪不限制（本模块不走扫码管理器）。
        AllowedCollectorTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        AllowedPlcTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            HardwareDeviceTypes.KeyenceMc,
            HardwareDeviceTypes.ModbusTcp,
            HardwareDeviceTypes.ModbusRtu
        },
        AllowedScanTypeIds = null,
        AllowedInstrumentTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { HardwareDeviceTypes.TH2518A30 },
        Channels = [],
    };

    /// <inheritdoc />
    public Type ProfileSectionType => typeof(InternalResistanceProfileSection);

    /// <inheritdoc />
    public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = [];

    /// <inheritdoc />
    /// <remarks>无数据链：结果由 <c>InternalResistanceSubStationRunner</c> 逐通道采集合成，
    /// 默认图为空图（档案页数据链编辑区无节点可编辑）。</remarks>
    public ProcessingGraphDefinition CreateDefaultGraph() => new();

    /// <summary>PLC 地址权限表按工位发布（地址来自点位表工位映射），供 PLC 设备功能页调试。</summary>
    public Func<int, IPlcAddressTable>? AddressTableFactory => InternalResistancePlcAddressTables.Create;

    /// <inheritdoc />
    /// <remarks>结果仅单值与 OK/NG：存盘与历史导出由模块自定义简化 CSV，不写框架通用模板的 X/Y/等级列。</remarks>
    public IModulePersistenceContribution? PersistenceContribution => InternalResistancePersistenceContribution.Instance;

    /// <inheritdoc />
    /// <remarks>只允许 MES 中转站上传；两侧子站差异由条码/工位名体现。</remarks>
    public IModuleUploadContribution? UploadContribution => MesRelayOnlyUploadContribution.Instance;

    /// <summary>电阻家族只走 MesRelay：开工检查（校验）+ 完工上传，上传独占。</summary>
    public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
        [new(IntegrationEndpointIds.MesRelay, IntegrationUse.PreTestValidation | IntegrationUse.ResultUpload, UploadExclusive: true)];

    /// <inheritdoc />
    /// <remarks>声明式贡献——在一次性服务集合上跑本模块自有 DI（<c>AddInternalResistanceSystem</c>），
    /// 返回其描述符清单交宿主转写进组合根。</remarks>
    public IEnumerable<ServiceDescriptor> ContributeServices()
    {
        ServiceCollection services = new();
        services.AddInternalResistanceSystem();
        return services;
    }

    /// <inheritdoc />
    /// <remarks>把本工位上下文登记为 Scoped（工厂闭包经 <see cref="StationRuntimeRequest.RootServices"/>
    /// 解析根单例 <see cref="InternalResistanceStateMachineFactory"/>）；整个工位请求传入上下文
    /// （绑定仪器名/PLC 客户端名/工位段 JSON 均按请求解析）。</remarks>
    public IEnumerable<ServiceDescriptor> ContributeStationServices(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        IServiceProvider rootServices = request.RootServices;
        ServiceCollection stationServices = new();
        stationServices.AddScoped(_ => ResolveFactory(rootServices).CreateStationContext(request));
        return stationServices;
    }

    /// <inheritdoc />
    /// <remarks>从本工位状态容器解析上下文（上一方法登记的 Scoped 服务），再装配其状态机；
    /// 上下文作为运行时返回（仪器在测试启动时经硬件注册表实时解析）。</remarks>
    public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        InternalResistanceStateMachineFactory factory = ResolveFactory(request.RootServices);
        InternalResistanceContext context = ResolveContext(request.RequireStateServices());
        factory.CreateMachine(context);

        return context;
    }

    /// <summary>取根单例工厂（本模块自有解析接缝）：缺失即组合根漏注册。</summary>
    private static InternalResistanceStateMachineFactory ResolveFactory(IServiceProvider rootServices) =>
        rootServices.GetService<InternalResistanceStateMachineFactory>()
        ?? throw new InvalidOperationException(
            $"未取到 {nameof(InternalResistanceStateMachineFactory)} 单例：组合根应经 AddInternalResistanceSystem 登记本模块基础设施");

    /// <summary>取本工位上下文（注册段登记的 Scoped 服务）：缺失即注册段与解析段失配。</summary>
    private static InternalResistanceContext ResolveContext(IServiceProvider stateServices) =>
        stateServices.GetService<InternalResistanceContext>()
        ?? throw new InvalidOperationException(
            $"未在本工位状态容器登记 {nameof(InternalResistanceContext)}：ContributeStationServices 与 CreateStationRuntime 失配");

    // ===== UI 贡献 =====

    /// <inheritdoc />
    /// <remarks>自定义主页：上方工位名/状态/手动条码/开始测试，下方每个启用子站一张结果卡片。</remarks>
    public Type? StationViewModelType => typeof(InternalResistanceStationViewModel);

    /// <inheritdoc />
    /// <remarks>由组合根解析共享依赖构造自定义主页 VM（经 <c>InternalResistanceModuleResourceDictionary</c>
    /// 的隐式模板渲染）；运行时非本模块返回 null 回退共享默认页。</remarks>
    public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);

        if (runtime is not InternalResistanceContext context)
        {
            return null;
        }

        return new InternalResistanceStationViewModel(
            context,
            services.GetRequiredService<IProfileManager>(),
            services.GetRequiredService<IConfigManager>(),
            services.GetRequiredService<ITestResultPersistenceService>(),
            services.GetRequiredService<INotificationService>(),
            services.GetRequiredService<SysSharedResources>(),
            // 上传为可选旁路（未注册容器时为 null，不影响测试与落库主链路）
            services.GetService<ResultUploadPayloadAssembler>(),
            services.GetService<ResultUploadDispatcher>(),
            // 上传编排解析器（未注册时为 null = 全量上传）
            services.GetService<UploadPlanProvider>());
    }

    /// <inheritdoc />
    public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];

    /// <inheritdoc />
    /// <remarks>提供设备调试卡片：仪器连接状态 + 常用命令按钮 + 自定义命令输入 + 响应回显。</remarks>
    public bool SupportsDeviceDebug => true;

    /// <inheritdoc />
    /// <remarks>运行时非本模块（强转 <see cref="InternalResistanceContext"/> 失败）返回 null；
    /// 否则构造单工位卡片 VM：命令经共享 <see cref="InternalResistanceInstrumentGate"/> 与自动化测试串行。</remarks>
    public IDeviceDebugStationPanel? CreateDeviceDebugPanel(IStationRuntime runtime, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);

        if (runtime is not InternalResistanceContext context)
        {
            return null;
        }

        return new InternalResistanceDebugPanelViewModel(
            context,
            services.GetRequiredService<InstrumentCommandCoordinator>());
    }

    /// <inheritdoc />
    /// <remarks>内腔电阻参数段编辑器（比较器/扫描模式/触发超时/通道总数/通道表）；VM 无参构造，宿主反射创建后交隐式模板渲染。</remarks>
    public ProfileSectionEditorDescriptor? ProfileSectionEditor => new(
        typeof(InternalResistanceProfileSectionEditorView),
        typeof(InternalResistanceProfileSectionEditorViewModel));

    /// <inheritdoc />
    /// <remarks>工位硬件设置下沉到本模块——面板上半部复用宿主共享硬件绑定模板
    /// （本模块能力声明已屏蔽采集器，实际只显 PLC/仪器绑定行），下半部是本模块
    /// 专属参数（条码长度/子站列表），序列化进工位配置的 ModuleSectionJson。</remarks>
    public StationSettingsPanelDescriptor? StationSettingsPanel => new(
        typeof(InternalResistanceStationSettingsPanelView),
        typeof(InternalResistanceStationSettingsPanelViewModel));

    /// <inheritdoc />
    /// <remarks>面板 ViewModel 无外部服务依赖，只需宿主硬件绑定面；
    /// 其样式所需的共享模板由宿主 HardwareSettingView 资源提供，在可视树内按 DynamicResource 解析。</remarks>
    public object? CreateStationSettingsPanel(IStationHardwareBinding hardware, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        return new InternalResistanceStationSettingsPanelViewModel();
    }

    /// <inheritdoc />
    public Uri? ResourceDictionaryUri => new Uri(
        "pack://application:,,,/AppFramework.Module.InternalResistance.UI;component/InternalResistanceModuleResourceDictionary.xaml",
        UriKind.Absolute);
}
