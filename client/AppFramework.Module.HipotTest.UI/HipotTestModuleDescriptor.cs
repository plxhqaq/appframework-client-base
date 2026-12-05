// ============================================================================
//  文件：HipotTestModuleDescriptor.cs
//  说明：绝缘耐压测试模块描述符（宿主注册契约）。向宿主声明：
//        - 标识/显示名/硬件能力（无采集器、无 PLC；扫码枪不限制——总线触发仪表测试）；
//        - 档案段类型（HipotTestProfileSection）与 DI 注册（AddHipotTestSystem）；
//        - 工位服务注册段（把工位上下文登记为每工位 DI 容器的 Scoped 服务）
//          与工位运行时创建（经该容器解析上下文并装配状态机）；
//        - 无数据链数据源（结果由模块内合成器从仪表步骤结果产出，不走图执行）；
//        - UI 贡献：宿主首个自定义工位主页（上方通用操作区 + 下方两张结果信息卡片）、
//          设备调试卡片（仪器命令交互）、档案段编辑器。
// ============================================================================

using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Manager;
using AppFramework.Module.HipotTest.Extensions;
using AppFramework.Module.HipotTest.Models;
using AppFramework.Module.HipotTest.Setting;
using AppFramework.Module.HipotTest.UI.ViewModels;
using AppFramework.Module.HipotTest.UI.Views;
using AppFramework.Module.HipotTest.Upload;
using AppFramework.Module.Integration;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.HipotTest.UI
{
    /// <summary>
    /// 绝缘耐压测试模块描述符。<see cref="ModuleId"/> 与 <see cref="HipotTestContext.ModuleIdValue"/> 一致，
    /// 作为档案分区与工位模块绑定的稳定键。Order=2 排在 TorqueTest=0、VirtualPosition=1 之后，默认模块不变。
    /// </summary>
    [TestModule(HipotTestContext.ModuleIdValue, Order = 2)]
    public sealed class HipotTestModuleDescriptor : ITestModuleDescriptor
    {
        /// <inheritdoc />
        public string ModuleId => HipotTestContext.ModuleIdValue;

        /// <inheritdoc />
        public string DisplayNameKey => "MOD_HipotTest";

        /// <inheritdoc />
        public ModuleCapabilities Capabilities { get; } = new()
        {
            // 绝缘耐压为仪表自动化测试：不使用采集器通道（空集合=无可选采集器），
            // 不使用 PLC（空集合=无可选 PLC，现场无 PLC）；扫码枪不限制（沿用宿主全部扫码实现）；
            // 仪器限 TH9110（工位行显示仪器绑定下拉，按白名单过滤仪器实例）。
            AllowedCollectorTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            AllowedPlcTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            AllowedScanTypeIds = null,
            AllowedInstrumentTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { HardwareDeviceTypes.TH9110 },
            Channels = [],
        };

        /// <inheritdoc />
        public Type ProfileSectionType => typeof(HipotTestProfileSection);

        /// <inheritdoc />
        public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = [];

        /// <inheritdoc />
        /// <remarks>无数据链：结果由 <c>HipotTestResultComposer</c> 从仪表步骤结果合成，
        /// 默认图为空图（档案页数据链编辑区无节点可编辑）。</remarks>
        public ProcessingGraphDefinition CreateDefaultGraph() => new();

        /// <inheritdoc />
        /// <remarks>预览页签仅声明「测试项」（见 <see cref="HipotPersistenceContribution"/>）：
        /// 本模块无曲线/无截图，总览图表区与其余默认页签只会显示空内容；
        /// 保存/导出沿用框架默认（声明全部），导出写入器零改动。</remarks>
        public IModulePersistenceContribution? PersistenceContribution { get; } = new HipotPersistenceContribution();

        /// <inheritdoc />
        /// <remarks>需求2：各通道发什么由模块决定（MES 只发判定项、数采只发直流耐压/绝缘电阻、
        /// MQTT 补 TestType 常量项）；异常由 <c>UploadPlanProvider</c> 隔离并回退全量。</remarks>
        public IModuleUploadContribution? UploadContribution { get; } = HipotUploadContribution.Instance;

        /// <summary>扫码外部校验只走 MES 过漏站（TestPermit193）；MesRelay 仅服务四个电阻模块。</summary>
        public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
            [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)];

        /// <inheritdoc />
        /// <remarks>声明式贡献——在一次性服务集合上跑本模块自有 DI（<c>AddHipotTestSystem</c>），
        /// 返回其描述符清单交宿主转写进组合根。</remarks>
        public IEnumerable<ServiceDescriptor> ContributeServices()
        {
            ServiceCollection services = new();
            services.AddHipotTestSystem();
            return services;
        }

        /// <inheritdoc />
        /// <remarks>把本工位上下文登记为 Scoped（工厂闭包经 <see cref="StationRuntimeRequest.RootServices"/>
        /// 解析根单例 <see cref="HipotTestStateMachineFactory"/>）；
        /// 工位绑定仪器名入参传入上下文（测试时按名解析仪表，未绑定回退首台）；
        /// 采集器绑定/PLC 客户端名入参在本模块忽略（能力声明已屏蔽采集器与 PLC）。</remarks>
        public IEnumerable<ServiceDescriptor> ContributeStationServices(StationRuntimeRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            IServiceProvider rootServices = request.RootServices;
            ServiceCollection stationServices = new();
            stationServices.AddScoped(_ =>
                ResolveFactory(rootServices).CreateStationContext(
                    request.StationName,
                    request.StationNumber,
                    request.ProfileName,
                    request.InstrumentName));
            return stationServices;
        }

        /// <inheritdoc />
        /// <remarks>从本工位状态容器解析上下文（上一方法登记的 Scoped 服务），再装配其状态机；
        /// 上下文作为运行时返回（仪表在测试启动时经硬件注册表实时解析）。</remarks>
        public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            HipotTestStateMachineFactory factory = ResolveFactory(request.RootServices);
            HipotTestContext context = ResolveContext(request.RequireStateServices());
            factory.CreateMachine(context);

            return context;
        }

        /// <summary>取根单例工厂（本模块自有解析接缝）：缺失即组合根漏注册。</summary>
        private static HipotTestStateMachineFactory ResolveFactory(IServiceProvider rootServices) =>
            rootServices.GetService<HipotTestStateMachineFactory>()
            ?? throw new InvalidOperationException(
                $"未取到 {nameof(HipotTestStateMachineFactory)} 单例：组合根应经 AddHipotTestSystem 登记本模块基础设施");

        /// <summary>取本工位上下文（注册段登记的 Scoped 服务）：缺失即注册段与解析段失配。</summary>
        private static HipotTestContext ResolveContext(IServiceProvider stateServices) =>
            stateServices.GetService<HipotTestContext>()
            ?? throw new InvalidOperationException(
                $"未在本工位状态容器登记 {nameof(HipotTestContext)}：ContributeStationServices 与 CreateStationRuntime 失配");

        // ===== UI 贡献 =====

        /// <inheritdoc />
        /// <remarks>宿主首个自定义主页：上方通用操作区（档案/条码/状态/总结果）+ 下方两张结果信息卡片。</remarks>
        public Type? StationViewModelType => typeof(HipotTestStationViewModel);

        /// <inheritdoc />
        /// <remarks>由组合根解析共享依赖构造自定义主页 VM（经 <c>HipotTestModuleResourceDictionary</c>
        /// 的隐式模板渲染）；运行时非本模块返回 null 回退共享默认页。</remarks>
        public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(runtime);
            ArgumentNullException.ThrowIfNull(services);

            if (runtime is not HipotTestContext context)
            {
                return null;
            }

            return new HipotTestStationViewModel(
                context,
                services.GetRequiredService<IProfileManager>(),
                services.GetRequiredService<IConfigManager>(),
                services.GetRequiredService<ITestResultPersistenceService>(),
                services.GetRequiredService<IScanManager>(),
                services.GetRequiredService<INotificationService>(),
                services.GetRequiredService<SysSharedResources>(),
                // 上传为可选旁路（未注册容器时为 null，不影响测试与落库主链路）
                services.GetService<ResultUploadPayloadAssembler>(),
                services.GetService<ResultUploadDispatcher>(),
                // 需求2：上传编排解析器（未注册时为 null = 全量上传）
                services.GetService<UploadPlanProvider>());
        }

        /// <inheritdoc />
        public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];

        /// <inheritdoc />
        /// <remarks>提供设备调试卡片：仪器连接状态 + 常用命令按钮 + 自定义命令输入 + 响应回显。</remarks>
        public bool SupportsDeviceDebug => true;

        /// <inheritdoc />
        /// <remarks>运行时非本模块（强转 <see cref="HipotTestContext"/> 失败）返回 null；
        /// 否则用组合根解析共享依赖构造单工位卡片 VM（携带工位绑定仪器名供解析，交由隐式模板渲染）。</remarks>
        public IDeviceDebugStationPanel? CreateDeviceDebugPanel(IStationRuntime runtime, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(runtime);
            ArgumentNullException.ThrowIfNull(services);

            if (runtime is not HipotTestContext context)
            {
                return null;
            }

            return new HipotTestDebugPanelViewModel(
                services.GetRequiredService<IHardwareRegistry>(),
                services.GetRequiredService<IStationRuntimeProvider>(),
                context.StationName,
                context.StationNumber,
                context.InstrumentName);
        }

        /// <inheritdoc />
        /// <remarks>绝缘耐压参数段编辑器（条码规则 + 整体超时）；VM 无参构造，宿主反射创建后交隐式模板渲染。</remarks>
        public ProfileSectionEditorDescriptor? ProfileSectionEditor => new(
            typeof(HipotTestProfileSectionEditorView),
            typeof(HipotTestProfileSectionEditorViewModel));

        /// <inheritdoc />
        /// <remarks>需求4：工位硬件设置下沉到本模块——面板上半部复用宿主共享硬件绑定模板
        /// （本模块能力声明已屏蔽采集器/PLC/图表，实际只显仪器绑定行），下半部是本模块
        /// 专属参数（测试模式/电压电流上限/升压时间），序列化进工位配置的 ModuleSectionJson。</remarks>
        public StationSettingsPanelDescriptor? StationSettingsPanel => new(
            typeof(HipotStationSettingsPanelView),
            typeof(HipotStationSettingsPanelViewModel));

        /// <inheritdoc />
        /// <remarks>面板 ViewModel 无外部服务依赖，只需宿主硬件绑定面；
        /// 其样式所需的共享模板由宿主 HardwareSettingView 资源提供，在可视树内按 DynamicResource 解析。</remarks>
        public object? CreateStationSettingsPanel(IStationHardwareBinding hardware, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(hardware);
            return new HipotStationSettingsPanelViewModel();
        }

        /// <inheritdoc />
        public Uri? ResourceDictionaryUri => new Uri(
            "pack://application:,,,/AppFramework.Module.HipotTest.UI;component/HipotTestModuleResourceDictionary.xaml",
            UriKind.Absolute);
    }
}
