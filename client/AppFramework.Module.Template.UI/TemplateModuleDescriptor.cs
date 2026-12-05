// ============================================================================
//  文件：TemplateModuleDescriptor.cs
//  说明：测试模块描述符骨架（实现 ITestModuleDescriptor）。「新建模块」的第一处必填点：
//        逐项把 TODO 替换为本模块真实实现。整体参照样板 AppFramework.Module.TorqueTest.UI\TorqueTestModuleDescriptor。
//  接入：实现完成后，在宿主 AppFramework\Extensions\TestModules.cs 的 All 清单追加一个实例，
//        并在宿主 App.xaml.cs 按描述符 ResourceDictionaryUri 动态合并本模块资源字典（无需在 App.xaml 手工加条目）。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module.Integration;
using AppFramework.Module.Template.Extensions;
using AppFramework.Module.Template.Models;
using AppFramework.Module.Template.UI.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.Template.UI
{
    /// <summary>
    /// 模板模块描述符骨架（<see cref="ITestModuleDescriptor"/> 全成员空实现 + TODO）。
    /// </summary>
    public sealed class TemplateModuleDescriptor : ITestModuleDescriptor
    {
        /// <summary>模块稳定标识（档案分区键 / 工位模块绑定键）。常量已下沉到逻辑段 TemplateStationRuntime.ModuleIdValue（避免逻辑回指 UI）；改模块名时改那里。</summary>
        /// <inheritdoc />
        public string ModuleId => TemplateStationRuntime.ModuleIdValue;

        /// <inheritdoc />
        // TODO: 在 AppFramework.Resources 的语言 resx 中补本键（中英），作为工位设置页「模块」下拉显示名。
        public string DisplayNameKey => "MOD_Template";

        /// <inheritdoc />
        // TODO: 声明本模块允许的硬件类型与所需通道角色。AllowedXxxTypeIds = null 表示不限制。
        public ModuleCapabilities Capabilities { get; } = new()
        {
            AllowedCollectorTypeIds = null, // 例：new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FY072" }
            AllowedPlcTypeIds = null,       // 例：new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "ModbusTcp" }
            AllowedScanTypeIds = null,
            AllowedInstrumentTypeIds = null, // 例：new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "TH9110" }，空集 = 不使用仪器
            Channels =
            [
                new ChannelRoleDescriptor("X", "MOD_ChannelRoleX", true),
                new ChannelRoleDescriptor("Y", "MOD_ChannelRoleY", true),
            ],
        };

        /// <inheritdoc />
        public Type ProfileSectionType => typeof(TemplateProfileSection);

        /// <inheritdoc />
        // TODO: 声明本模块自有 DI（如状态机工厂）。G6-7（A2）：改为声明式——在一次性服务集合上跑
        //       AddTemplateModuleSystem()，返回其描述符清单交宿主转写；本模块不再直接操作宿主容器。
        public IEnumerable<ServiceDescriptor> ContributeServices()
        {
            // 本模块自有服务（状态机工厂/上下文等）——参照样板 AddTorqueTestSystem()
            ServiceCollection services = new();
            services.AddTemplateModuleSystem();
            return services;
            // 档案段登记（ModuleId→ProfileSectionType）已上移到宿主，不再在此产生静态副作用。
        }

        /// <inheritdoc />
        /// <remarks>
        /// G6-7（A2）契约示范：新模块如需登记「每工位一份」的状态（如上下文），改为**声明式**返回描述符清单，
        /// 而不是直接操作容器。真实模块写法（参照 TorqueTestModuleDescriptor / VirtualPositionModuleDescriptor）：
        /// <code>
        /// IServiceProvider root = request.RootServices;
        /// ServiceCollection services = new();
        /// services.AddScoped(_ => ResolveFactory(root).CreateStationContext(
        ///     request.StationName, request.StationNumber, request.ProfileName,
        ///     request.CollectorBinding, request.PlcClientName));
        /// return services;
        /// </code>
        /// 随后 <see cref="CreateStationRuntime"/> 内用
        /// <c>request.RequireStateServices().GetService&lt;XxxContext&gt;()</c> 解析出上下文，
        /// 调工厂的 <c>CreateMachine(context)</c> 完成状态机装配，返回上下文实例（即运行时）。
        /// Template 作为样例不接入工程、无真实每工位状态——返回空集合即走默认路径（行为等价）。
        /// </remarks>
        public IEnumerable<ServiceDescriptor> ContributeStationServices(StationRuntimeRequest request) => [];

        /// <inheritdoc />
        // TODO: 用本模块状态机工厂创建运行时并返回 IStationRuntime（样板包装 TorqueTestStateMachineFactory）。
        // G7-7 选项② 续：真实模块的 CreateStationRuntime 从 request.RequireStateServices() 解析
        // 上文 ContributeStationServices 登记的 Scoped 上下文，再调工厂 CreateMachine(context)，
        // 最后 return context（上下文即运行时）。Template 暂直构运行时骨架，不拆两段。
        public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
        {
            ArgumentNullException.ThrowIfNull(request);
            return new TemplateStationRuntime(request);
        }

        // ===== 外部接口绑定（第八面） =====

        /// <inheritdoc />
        /// <remarks>
        /// 模块通过这一面声明「本模块要用哪些外部接口、干什么」，宿主据此注入端点与校验实现；
        /// UI 的「外部接口设置」页、预检路由与上传路由都从这里生成，新增接口无需改设置页/WebApi。
        /// 本模板默认不接任何外部接口（空声明 = 只走本地档案规则），保留两行示例按需启用：
        /// <code>
        /// public IReadOnlyList&lt;ModuleIntegrationBinding&gt; IntegrationBindings { get; } =
        /// [
        ///     // 测试前校验走 MES 过漏站（TestPermit193）；MesRelay 仅服务四个电阻电容模块，不要给本模块声明
        ///     new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation),
        ///     // 结果上传独占某端点时再加：new(IntegrationEndpointIds.Mes, IntegrationUse.ResultUpload, UploadExclusive: true)
        /// ];
        /// </code>
        /// </remarks>
        public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } = [];

        // ===== 数据链数据源声明 =====

        /// <inheritdoc />
        // TODO: 声明本模块可用数据源键（虚位三段式样例：{Go1, Go2, Back}）。
        public IReadOnlyList<DataSourceDescriptor> DataSources { get; } =
        [
            new DataSourceDescriptor("Go", "ARC_CurveGo", "#F5222D", true),
            new DataSourceDescriptor("Back", "ARC_CurveBack", "#1677FF", false),
            new DataSourceDescriptor("Total", "ARC_CurveTotal", "#52C41A", false),
        ];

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
        /// <remarks>
        /// 形态 (a)：常规单测试工位 → 返回 null，复用宿主共享默认主页（StationViewModel/StationView）。
        /// 形态 (b)：复合工位（如按键）→ 返回自定义主页 VM 类型，并在 ResourceDictionary 声明隐式模板。
        /// </remarks>
        public Type? StationViewModelType => null;

        /// <inheritdoc />
        public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
            => null; // TODO(形态 b)：return new TemplateStationViewModel(station, runtime, ...);

        /// <inheritdoc />
        // 设备调试形态已统一为「宿主单页 + 模块贡献工位卡片」，不再以 Pages 贡献整页。
        public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];

        /// <inheritdoc />
        // TODO: 若本模块工位需要设备调试卡片，置 true 并在 CreateDeviceDebugPanel 返回卡片 VM；否则置 false。
        public bool SupportsDeviceDebug => true;

        /// <inheritdoc />
        /// <remarks>样例：运行时为本模块 <see cref="TemplateStationRuntime"/> 时返回一张占位卡片 VM，否则 null。</remarks>
        public IDeviceDebugStationPanel? CreateDeviceDebugPanel(IStationRuntime runtime, IServiceProvider services)
        {
            ArgumentNullException.ThrowIfNull(runtime);

            // TODO: 非本模块运行时返回 null；本模块如共享依赖，可用 services 解析后注入卡片 VM。
            return runtime is TemplateStationRuntime
                ? new TemplateStationDebugPanelViewModel(runtime.StationName, runtime.StationNumber)
                : null;
        }

        /// <inheritdoc />
        // TODO: 提供档案段编辑器（迁自宿主档案页的本模块参数编辑区）；无则返回 null（档案页仅编辑通用段 + 数据链）。
        public ProfileSectionEditorDescriptor? ProfileSectionEditor => null;

        /// <inheritdoc />
        public Uri? ResourceDictionaryUri => new Uri(
            "pack://application:,,,/AppFramework.Module.Template.UI;component/TemplateModuleResourceDictionary.xaml",
            UriKind.Absolute);
    }
}
