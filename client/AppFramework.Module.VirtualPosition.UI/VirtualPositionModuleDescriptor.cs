// ============================================================================
//  文件：VirtualPositionModuleDescriptor.cs
//  说明：虚位测试模块描述符（镜像 TorqueTestModuleDescriptor）。向宿主声明：
//        - 标识/显示名/硬件能力（C2A4 采集卡为首选采集器，兼容 FY072；ModbusTcp PLC，X/Y 双通道必需）；
//        - 档案段类型（VirtualPositionProfileSection）与 DI 注册（AddVirtualPositionSystem）；
//        - 工位服务注册段（把工位上下文登记为每工位 DI scope 的 Scoped 服务，G7-7 选项②）
//          与工位运行时创建（经该 scope 解析上下文并装配状态机）；
//        - 数据链数据源声明（Go/Back/Go2/Total）与默认图生成；
//        - UI 贡献：复用宿主共享默认主页（CreateStationViewModel => null），
//          另贡献「设备调试」页（承载 WS3 操作权限解锁宽限改造）。
// ============================================================================

using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Data.Processing.Legacy;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.Integration;
using AppFramework.Module.VirtualPosition.Case;
using AppFramework.Module.VirtualPosition.Extensions;
using AppFramework.Module.VirtualPosition.Models;
using AppFramework.Module.VirtualPosition.Setting;
using AppFramework.Module.VirtualPosition.UI.ViewModels;
using AppFramework.Module.VirtualPosition.UI.Views;
using AppFramework.Module.VirtualPosition.Upload;
using AppFramework.Service.Persistence.Cases;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.VirtualPosition.UI
{
    /// <summary>
    /// 虚位测试模块描述符。<see cref="ModuleId"/> 与 <see cref="VirtualPositionContext.ModuleIdValue"/> 一致，
    /// 作为档案分区与工位模块绑定的稳定键。
    /// </summary>
    [TestModule(VirtualPositionContext.ModuleIdValue, Order = 1)] // G6-11：扫描装配标记；Order=1 → 非默认，镜像扭力双项目结构追加在后
    public sealed class VirtualPositionModuleDescriptor : ITestModuleDescriptor, ICaseCurveAdapter,
        ICaseChartSpecProvider, ILegacyStationPanelTemplateProvider
    {
        /// <inheritdoc />
        public string ModuleId => VirtualPositionContext.ModuleIdValue;

        /// <inheritdoc />
        public string DisplayNameKey => "MOD_VirtualPosition";

        /// <inheritdoc />
        public ModuleCapabilities Capabilities { get; } = new()
        {
            // 虚位测试首选 C2A4 采集卡（EtherCAT 力/编码器），兼容 FY072 采集盒；PLC 限 ModbusTcp；
            // 扫码枪不限制（沿用宿主全部扫码实现）
            AllowedCollectorTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                HardwareDeviceTypes.C2A4,
                HardwareDeviceTypes.Fy072,
            },
            AllowedPlcTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { HardwareDeviceTypes.ModbusTcp },
            AllowedScanTypeIds = null,
            // 仪器为无关硬件：空集合 = 工位设置页不显示仪器绑定（测试类型必须之外不配置）
            AllowedInstrumentTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            Channels =
            [
                new ChannelRoleDescriptor("X", "MOD_ChannelRoleX", true),
                new ChannelRoleDescriptor("Y", "MOD_ChannelRoleY", true),
            ],
        };

        /// <inheritdoc />
        public Type ProfileSectionType => typeof(VirtualPositionProfileSection);

        /// <inheritdoc />
        /// <remarks>虚位模块声明 PLC 地址权限表（配置驱动：按工位从
        /// VirtualPositionAddressSettings 取址生成；经上下文安装的 PlcAccessGuard
        /// 单点拦截读写方向不符的调用）。</remarks>
        public Func<int, IPlcAddressTable>? AddressTableFactory => VirtualPositionPlcAddressTable.Create;

        // ===== 上传编排贡献（需求2）=====

        /// <inheritdoc />
        /// <remarks>各通道发什么由模块决定（MES 只发判定项、数采只发关键项、MQTT 补 TestType 常量项）；
        /// 异常由 <c>UploadPlanProvider</c> 隔离并回退全量。</remarks>
        public IModuleUploadContribution? UploadContribution => VirtualPositionUploadContribution.Instance;

        /// <summary>扫码外部校验只走 MES 过漏站（TestPermit193）；MesRelay 仅服务四个电阻模块。</summary>
        public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
            [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)];

        /// <inheritdoc />
        public IReadOnlyList<DataSourceDescriptor> DataSources { get; } =
        [
            new DataSourceDescriptor("Go", "ARC_CurveGo", "#F5222D", true),
            new DataSourceDescriptor("Back", "ARC_CurveBack", "#1677FF", false),
            new DataSourceDescriptor("Go2", "ARC_CurveGo2", "#FA8C16", false),
            new DataSourceDescriptor("Total", "ARC_CurveTotal", "#52C41A", false),
        ];

        /// <inheritdoc />
        /// <remarks>虚位老程序的 <c>ArchiveTestType</c> 编号（<c>...ByInflectionPoint</c> 家族）：
        /// 20-35 与 1-17 同语义，36-38 不支持（只输出前置算好的参考点，无曲线计算可映射）。
        /// 与扭力表在 20-31 段完全冲突，故必须随模块声明，见 <see cref="LegacyTypeCatalog.VirtualPosition"/>。</remarks>
        public LegacyTestTypeMapping LegacyImportMapping => LegacyTypeCatalog.VirtualPosition;

        /// <inheritdoc />
        /// <remarks>G6-7（A2）：声明式贡献——在一次性服务集合上跑本模块自有 DI（<c>AddVirtualPositionSystem</c>），
        /// 返回其描述符清单交宿主转写进组合根；本模块不再直接操作宿主容器。
        /// 档案段登记（ModuleId→ProfileSectionType）已上移到宿主，不再在此产生静态副作用。</remarks>
        public IEnumerable<ServiceDescriptor> ContributeServices()
        {
            ServiceCollection services = new();
            services.AddVirtualPositionSystem();
            return services;
        }

        /// <inheritdoc />
        /// <remarks>G6-7（A2）：由命令式 <c>RegisterStationServices</c> 改为声明式 <c>ContributeStationServices</c>——
        /// 在一次性服务集合上把本工位上下文登记为 Scoped（工厂闭包经 <see cref="StationRuntimeRequest.RootServices"/>
        /// 解析根单例 <see cref="VirtualPositionStateMachineFactory"/>，根单例不由工位状态容器代管），返回描述符清单交
        /// 宿主 Build 出工位状态容器。语义与旧路径逐字一致。</remarks>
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
                    request.CollectorBinding,
                    string.IsNullOrWhiteSpace(request.PlcClientName) ? null : request.PlcClientName));
            return stationServices;
        }

        /// <inheritdoc />
        /// <remarks>从本工位状态容器解析上下文（上一方法登记的 Scoped 服务），再装配其状态机；
        /// 上下文作为运行时返回，语义与旧路径一致（旧路径由工厂内部 new 并用回调捕获）。</remarks>
        public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);

            VirtualPositionStateMachineFactory factory = ResolveFactory(request.RootServices);
            VirtualPositionContext context = ResolveContext(request.RequireStateServices());
            factory.CreateMachine(context);

            return context;
        }

        /// <summary>取根单例工厂（本模块自有解析接缝，非散落的服务定位）：
        /// 缺失即组合根漏注册，给出比框架异常更可诊断的模块自有文案。</summary>
        private static VirtualPositionStateMachineFactory ResolveFactory(IServiceProvider rootServices) =>
            rootServices.GetService<VirtualPositionStateMachineFactory>()
            ?? throw new InvalidOperationException(
                $"未取到 {nameof(VirtualPositionStateMachineFactory)} 单例：组合根应经 AddVirtualPositionSystem 登记本模块基础设施");

        /// <summary>取本工位上下文（注册段登记的 Scoped 服务）：缺失即注册段与解析段失配（编排时序/契约被绕过）。</summary>
        private static VirtualPositionContext ResolveContext(IServiceProvider stateServices) =>
            stateServices.GetService<VirtualPositionContext>()
            ?? throw new InvalidOperationException(
                $"未在本工位状态容器登记 {nameof(VirtualPositionContext)}：ContributeStationServices 与 CreateStationRuntime 失配");

        /// <inheritdoc />
        public ProcessingGraphDefinition CreateDefaultGraph()
        {
            ProcessingGraphDefinition graph = new();
            double y = 60;
            int index = 1;
            foreach (DataSourceDescriptor source in DataSources)
            {
                graph.Nodes.Add(new GraphNode
                {
                    Id = $"src{index}",
                    Kind = NodeKind.Source,
                    Name = source.Key,
                    InputKey = source.Key,
                    EditorX = 40,
                    EditorY = y,
                });
                y += 140;
                index++;
            }
            return graph;
        }

        // ===== UI 贡献 =====

        /// <inheritdoc />
        /// <remarks>虚位为常规单测试工位，复用宿主共享默认主页（不提供自定义主页 VM 类型）。</remarks>
        public Type? StationViewModelType => null;

        /// <inheritdoc />
        public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
            => null;

        /// <inheritdoc />
        public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];

        /// <inheritdoc />
        /// <remarks>虚位工位提供设备调试卡片（含 WS3 解锁宽限）：由宿主统一页按工位回调 <see cref="CreateDeviceDebugPanel"/>。</remarks>
        public bool SupportsDeviceDebug => true;

        /// <inheritdoc />
        /// <remarks>运行时非本模块（强转 <see cref="VirtualPositionContext"/> 失败）返回 null；否则用组合根
        /// 解析共享依赖构造卡片服务上下文，再产出单工位卡片 VM（交由隐式模板渲染）。</remarks>
        public IDeviceDebugStationPanel? CreateDeviceDebugPanel(IStationRuntime runtime, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(runtime);
            ArgumentNullException.ThrowIfNull(services);

            if (runtime is not VirtualPositionContext)
            {
                return null;
            }

            return new StationDebugPanelViewModel(CreateDebugContext(services), runtime.StationName, runtime.StationNumber);
        }

        /// <inheritdoc />
        /// <remarks>主页顶部实时通道读数卡片：与设备调试卡片同源（同一采集器实时快照 +
        /// 同一套通道显示名/单位解析），只取工位绑定的前两个通道（X/Y）；
        /// 运行时非本模块返回 null（宿主不显示卡片）。</remarks>
        public IStationChannelReadout? CreateStationChannelReadout(IStationRuntime runtime, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(runtime);
            ArgumentNullException.ThrowIfNull(services);

            if (runtime is not VirtualPositionContext)
            {
                return null;
            }

            return new VirtualPositionStationChannelReadout(runtime.StationName, CreateDebugContext(services));
        }

        /// <summary>构造设备调试/主页读数共用的服务上下文（两者数据口径必须一致，故共用同一构造）。</summary>
        private static VirtualPositionDebugPanelContext CreateDebugContext(IServiceProvider services)
            => new(
                services.GetRequiredService<IStationRuntimeProvider>(),
                services.GetRequiredService<IChannelZeroService>(),
                services.GetRequiredService<IConfigManager>(),
                services.GetServices<ICollectorPluginDescriptor>(),
                services.GetServices<ICollectorChannelSource>());

        /// <inheritdoc />
        /// <remarks>虚位参数段编辑器（镜像 TorqueTest 档案编辑区；历史遗留的测试类型/下降沿选项/疲劳循环数已下线）；
        /// VM 无参构造，宿主反射创建后交隐式模板渲染。</remarks>
        public ProfileSectionEditorDescriptor? ProfileSectionEditor => new(
            typeof(VirtualPositionProfileSectionEditorView),
            typeof(VirtualPositionProfileSectionEditorViewModel));

        /// <inheritdoc />
        /// <remarks>需求4：工位硬件设置下沉到本模块——面板上半部复用宿主共享硬件绑定模板
        /// （采集器/通道/PLC/扫码枪/图表外观，显隐由宿主按模块能力驱动），下半部是本模块
        /// 专属参数（单位/机械原点偏移/公差带），序列化进工位配置的 ModuleSectionJson。</remarks>
        public StationSettingsPanelDescriptor? StationSettingsPanel => new(
            typeof(VirtualPositionStationSettingsPanelView),
            typeof(VirtualPositionStationSettingsPanelViewModel));

        /// <inheritdoc />
        /// <remarks>面板 ViewModel 无外部服务依赖，只需宿主硬件绑定面；
        /// 其样式所需的共享模板由宿主 HardwareSettingView 资源提供，在可视树内按 DynamicResource 解析。</remarks>
        public object? CreateStationSettingsPanel(IStationHardwareBinding hardware, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(hardware);
            return new VirtualPositionStationSettingsPanelViewModel();
        }

        /// <inheritdoc />
        public Uri? ResourceDictionaryUri => new Uri(
            "pack://application:,,,/AppFramework.Module.VirtualPosition.UI;component/VirtualPositionModuleResourceDictionary.xaml",
            UriKind.Absolute);

        // ===== 批量导出贡献（可选能力接口，框架按 is 分派；纯委托，无逻辑）=====

        /// <summary>老结构图表/面板的 Canvas 与曲线规格来自老程序 <c>InitChart()</c> 的逐字段转录。</summary>
        private static VirtualPositionCaseCurveAdapter CaseAdapter => VirtualPositionCaseCurveAdapter.Instance;

        /// <inheritdoc />
        public string TotalSourceKey => CaseAdapter.TotalSourceKey;

        /// <inheritdoc />
        public IReadOnlyList<string> SegmentSourceKeys => CaseAdapter.SegmentSourceKeys;

        /// <inheritdoc />
        public IReadOnlyList<CaseTotalCurveLocator> GetTotalCurveLocators(CaseStorageLayout layout)
            => CaseAdapter.GetTotalCurveLocators(layout);

        /// <inheritdoc />
        public bool TrySplitTotalCurve(
            CurveData totalCurve, out IReadOnlyDictionary<string, CurveData> inputs, out string? error)
            => CaseAdapter.TrySplitTotalCurve(totalCurve, out inputs, out error);

        /// <inheritdoc />
        public bool TryMergeInputs(
            IReadOnlyDictionary<string, CurveData> inputs, out CurveData? totalCurve, out string? error)
            => CaseAdapter.TryMergeInputs(inputs, out totalCurve, out error);

        /// <inheritdoc />
        public CaseCurveFileSchema GetLegacyCurveFileSchema() => CaseAdapter.GetLegacyCurveFileSchema();

        /// <inheritdoc />
        public CaseChartSpec GetChartSpec(CaseChartRenderContext context)
            => VirtualPositionCaseChartSpecProvider.Instance.GetChartSpec(context);

        /// <inheritdoc />
        public string GetLegacyStationPanelTemplateJson()
            => VirtualPositionLegacyStationPanelTemplateProvider.Instance.GetLegacyStationPanelTemplateJson();
    }
}
