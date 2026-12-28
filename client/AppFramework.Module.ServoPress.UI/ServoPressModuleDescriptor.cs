// ============================================================================
//  文件：ServoPressModuleDescriptor.cs
//  说明：伺服压机测试模块描述符（宿主注册契约）。向宿主声明：
//        - 标识/显示名/硬件能力（无采集器、无仪器、无 PLC：压机为独立硬件、自带 Modbus-RTU 传输，
//          工位只绑定伺服压机实例；扫码枪不限制——条码仅作序列号，触发由上位机/软件指令完成）；
//        - 档案段类型（ServoPressProfileSection）与 DI 注册（AddServoPressModuleSystem）；
//        - 工位服务注册段（把工位上下文登记为每工位 DI 容器的 Scoped 服务）
//          与工位运行时创建（经该容器解析上下文并装配状态机）；
//        - 无数据链数据源（测试项由模块内 ServoPressResultComposer 从逐步采样合成，
//          档案页因此不显示「数据链」页签）；
//        - UI 贡献：自定义工位主页（步序列表 + 实时曲线 + 关键结果项）、
//          档案段编辑器（步序管理页）、工位设置面板（非步序参数）、设备调试卡片。
// ============================================================================

using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.ServoPress.Addressing;
using AppFramework.Module.ServoPress.Extensions;
using AppFramework.Module.ServoPress.Models;
using AppFramework.Module.ServoPress.Runtime;
using AppFramework.Module.ServoPress.Setting;
using AppFramework.Module.ServoPress.UI.ViewModels;
using AppFramework.Module.ServoPress.UI.Views;
using AppFramework.Module.ServoPress.Upload;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.ServoPress.UI
{
    /// <summary>
    /// 伺服压机测试模块描述符。<see cref="ModuleId"/> 与 <see cref="ServoPressContext.ModuleIdValue"/> 一致，
    /// 作为档案分区与工位模块绑定的稳定键。Order=10 排在既有模块之后，默认模块不变。
    /// </summary>
    [TestModule(ServoPressContext.ModuleIdValue, Order = 10)]
    public sealed class ServoPressModuleDescriptor : ITestModuleDescriptor
    {
        /// <inheritdoc />
        public string ModuleId => ServoPressContext.ModuleIdValue;

        /// <inheritdoc />
        public string DisplayNameKey => "MOD_ServoPress";

        /// <inheritdoc />
        public ModuleCapabilities Capabilities { get; } = new()
        {
            // 伺服压机为「串口 Modbus-RTU 从站驱动机构」测试：压机已升级为独立硬件（自带 IServoPressTransport），
            // 故不使用采集器通道、仪器，且**不再绑定 PLC**（PLC 允许类型为空集 = 不使用，设置页隐藏 PLC 行）；
            // 工位只绑定伺服压机实例（ServoPressName），寄存器读写经该压机实例的内建 RTU 传输直达从站；
            // 伺服压机白名单只放行信捷 HPF 专机；
            // 扫码枪沿用宿主全部扫码实现（条码只作序列号，不参与机构控制）。
            AllowedCollectorTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            AllowedPlcTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            AllowedScanTypeIds = null,
            AllowedInstrumentTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            AllowedServoPressTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { HardwareDeviceTypes.XinjeHpfServoPress },
            Channels = [],
        };

        /// <inheritdoc />
        public Type ProfileSectionType => typeof(ServoPressProfileSection);

        /// <inheritdoc />
        /// <remarks>数据链数据源：实时压装曲线 PressCurve + 稳态标量 MaxPressure / FinalPressure。</remarks>
        public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = ServoPressDataChainDefaults.DataSources;

        /// <inheritdoc />
        /// <remarks>默认链：最大压力源 → 输出“最大压力”（界面显示/参与判定）→ 数据持久化（Persist.DataSink）。</remarks>
        public ProcessingGraphDefinition CreateDefaultGraph() => ServoPressDataChainDefaults.CreateDefaultGraph();

        /// <inheritdoc />
        /// <remarks>各通道发什么由模块决定（MQTT/IoT/DataSend 全量、MES 只发判定项、
        /// MESSendValue 只要总结果）；异常由 <c>UploadPlanProvider</c> 隔离并回退全量。</remarks>
        public IModuleUploadContribution? UploadContribution { get; } = ServoPressUploadContribution.Instance;

        /// <inheritdoc />
        public IModulePersistenceContribution? PersistenceContribution { get; } = ServoPressPersistenceContribution.Instance;

        /// <summary>扫码外部校验只走 MES 过漏站（TestPermit193）；MesRelay 仅服务四个电阻模块。</summary>
        public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
            [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)];

        /// <inheritdoc />
        public Func<int, IPlcAddressTable>? AddressTableFactory => ServoPressPlcAddressTable.Create;

        /// <inheritdoc />
        /// <remarks>声明式贡献——在一次性服务集合上跑本模块自有 DI（<c>AddServoPressModuleSystem</c>），
        /// 返回其描述符清单交宿主转写进组合根。</remarks>
        public IEnumerable<ServiceDescriptor> ContributeServices()
        {
            ServiceCollection services = new();
            services.AddServoPressModuleSystem();
            return services;
        }

        /// <inheritdoc />
        /// <remarks>把本工位上下文登记为 Scoped（工厂闭包经 <see cref="StationRuntimeRequest.RootServices"/>
        /// 解析根单例 <see cref="ServoPressStateMachineFactory"/>）；工位绑定的 PLC 连接名与伺服压机实例名
        /// 入参传入上下文（压机优先按名从硬件注册表解析，取不到回退 PLC；未绑定回退首个）。</remarks>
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
                    request.PlcClientName,
                    request.ServoPressName));
            return stationServices;
        }

        /// <inheritdoc />
        /// <remarks>从本工位状态容器解析上下文（上一方法登记的 Scoped 服务），再装配其状态机；
        /// 上下文作为运行时返回（PLC 在测试启动时经硬件注册表实时解析）。</remarks>
        public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            ServoPressStateMachineFactory factory = ResolveFactory(request.RootServices);
            ServoPressContext context = ResolveContext(request.RequireStateServices());
            factory.CreateMachine(context);

            return context;
        }

        /// <summary>取根单例工厂（本模块自有解析接缝）：缺失即组合根漏注册。</summary>
        private static ServoPressStateMachineFactory ResolveFactory(IServiceProvider rootServices) =>
            rootServices.GetService<ServoPressStateMachineFactory>()
            ?? throw new InvalidOperationException(
                $"未取到 {nameof(ServoPressStateMachineFactory)} 单例：组合根应经 AddServoPressModuleSystem 登记本模块基础设施");

        /// <summary>取本工位上下文（注册段登记的 Scoped 服务）：缺失即注册段与解析段失配。</summary>
        private static ServoPressContext ResolveContext(IServiceProvider stateServices) =>
            stateServices.GetService<ServoPressContext>()
            ?? throw new InvalidOperationException(
                $"未在本工位状态容器登记 {nameof(ServoPressContext)}：ContributeStationServices 与 CreateStationRuntime 失配");

        // ===== UI 贡献 =====

        /// <inheritdoc />
        /// <remarks>自定义主页：上方通用操作区（档案/条码/状态/总结果）、中部步序列表 + 实时曲线、
        /// 下方关键结果项（全部取自 PLC 实时快照，不读数据链）。</remarks>
        public Type? StationViewModelType => typeof(ServoPressStationViewModel);

        /// <inheritdoc />
        /// <remarks>由组合根解析共享依赖构造自定义主页 VM（经 <c>ServoPressModuleResourceDictionary</c>
        /// 的隐式模板渲染）；运行时非本模块返回 null 回退共享默认页。</remarks>
        public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(runtime);
            ArgumentNullException.ThrowIfNull(services);

            if (runtime is not ServoPressContext context)
            {
                return null;
            }

            return new ServoPressStationViewModel(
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
                // 上传编排解析器（未注册时为 null = 全量上传）
                services.GetService<UploadPlanProvider>());
        }

        /// <inheritdoc />
        public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];

        /// <inheritdoc />
        /// <remarks>提供设备调试卡片：PLC 连接状态 + 实时状态/步序 + 手动按钮组 + 寄存器读写调试。</remarks>
        public bool SupportsDeviceDebug => true;

        /// <inheritdoc />
        /// <remarks>运行时非本模块（强转 <see cref="ServoPressContext"/> 失败）返回 null；
        /// 否则构造单工位卡片 VM（携带工位上下文，PLC 经其已装权限表的网关读写）。</remarks>
        public IDeviceDebugStationPanel? CreateDeviceDebugPanel(IStationRuntime runtime, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(runtime);

            return runtime is not ServoPressContext context
                ? null
                : new ServoPressDeviceDebugPanelViewModel(context);
        }

        /// <inheritdoc />
        /// <remarks>伺服压机参数段编辑器（步序管理页，最多 64 步）；VM 无参构造，
        /// 宿主反射创建后交隐式模板渲染。</remarks>
        public ProfileSectionEditorDescriptor? ProfileSectionEditor => new(
            typeof(ServoPressProfileSectionEditorView),
            typeof(ServoPressProfileSectionEditorViewModel));

        /// <inheritdoc />
        /// <remarks>伺服压机已升级为独立硬件（需求4）：文档中的设备级参数跟着压机硬件实例走，
        /// 不再挂在工位段。旧工位段面板（<c>StationSettingsPanel</c>）因此不再声明。</remarks>
        public IHardwareParametersPanel? CreateHardwareParametersPanel(
            string hardwareCategory,
            string typeId,
            IServiceProvider services)
        {
            // 仅伺服压机硬件类别 + 本模块支持的类型才提供参数面板；
            // 其余硬件（PLC/采集器/扫码枪/仪器）一律不贡献。
            if (!string.Equals(hardwareCategory, nameof(HardwareCategory.ServoPress), StringComparison.Ordinal))
            {
                return null;
            }

            return string.Equals(typeId, HardwareDeviceTypes.XinjeHpfServoPress, StringComparison.OrdinalIgnoreCase)
                ? new ServoPressStationSettingsPanelViewModel()
                : null;
        }

        /// <inheritdoc />
        public Uri? ResourceDictionaryUri => new(
            "pack://application:,,,/AppFramework.Module.ServoPress.UI;component/ServoPressModuleResourceDictionary.xaml");
    }
}
