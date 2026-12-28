using AppFramework.Data.Processing.Legacy;
using AppFramework.Data.Processing.Models;
using AppFramework.Entity.SysUserManage.Base;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Service.Profile.Models;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module
{
    // =====================================================================================
    //  G6-6/G6-7 契约分层（阶段 A）+ 阶段 2 持久化扩展 + 需求2 上传编排扩展 + 老档案导入映射下沉
    //  —— 原 18 成员的 `ITestModuleDescriptor` 按角色拆为七面，marker 只做聚合、自身声明 0 成员：
    //    · IModuleIdentity                      4 成员：纯元数据（Id/显示名键/能力/档案段类型）
    //    · IModuleUiContribution               13 成员：主页 VM 类型/主页每行工位列数声明/自有页面/档案段编辑器/资源字典/设备调试卡/工位设置面板/主页通道读数卡/硬件参数面板
    //    · IModuleRuntimeFactory                4 成员：工位运行时工厂/数据链源/PLC 地址表工厂（A2 后不含 IServiceCollection）
    //    · IModuleServiceRegistrar              2 成员：声明式服务贡献（返回 ServiceDescriptor 清单，模块不再直操容器）
    //    · IModulePersistenceContributionProvider 1 成员：持久化贡献声明（返回 null = 框架默认全量行为）
    //    · IModuleUploadContributionProvider    1 成员：上传编排贡献声明（返回 null = 框架全量上传行为）
    //    · IModuleLegacyImportContribution      1 成员：老档案测试类型映射声明（返回 null = 框架默认表）
    //    · IModuleIntegrationContribution       1 成员：外部集成端点绑定声明（默认空 = 不接入新路由）
    //
    //  迁移策略：
    //   ① marker `ITestModuleDescriptor : 七面` 保持向后兼容，descriptor 实现类与消费者零改动；
    //   ② 消费者可按角色收窄类型（`IModuleUiContribution ui = descriptor;` 等），逐步替换整包依赖；
    //   ③ A2（G6-7）已将 DI 注册从 `IServiceCollection` 命令式改为 `IModuleServiceRegistrar` 声明式贡献；
    //      尚余 A2b：把 UI 贡献面的 `IServiceProvider` 换成 `IModuleEnvironment` 白名单（跨程序集可见性
    //      + 需真机回归，另起一次聚焦）。
    //
    //  护栏测试：`client/tests/AppFramework.Client.Tests/Modules/ITestModuleDescriptorSurfaceTests.cs` 与
    //  `IModuleServiceRegistrarContractTests.cs`——断言各面成员集合互斥、marker 无自有成员、descriptor 可 `is`
    //  分派，且注册面不再出现 IServiceCollection / 不暴露通用容器入口。
    // =====================================================================================

    /// <summary>
    /// 模块身份元数据（纯读、可缓存、跨消费者通用）。
    /// 编排/注册/档案分区等只需要身份的场景应依赖本接口，而非整包 descriptor。
    /// </summary>
    public interface IModuleIdentity
    {
        /// <summary>模块唯一标识（如 "TorqueTest"，档案/配置分区键）</summary>
        string ModuleId { get; }

        /// <summary>显示名的国际化资源键</summary>
        string DisplayNameKey { get; }

        /// <summary>硬件能力约束（屏蔽不允许的硬件实现、声明所需通道角色）</summary>
        ModuleCapabilities Capabilities { get; }

        /// <summary>模块档案段类型（Newtonsoft 反序列化用）</summary>
        Type ProfileSectionType { get; }
    }

    /// <summary>
    /// 模块对宿主 UI 的贡献面：主页 VM 类型、侧栏页、档案段编辑器、资源字典、设备调试卡。
    /// 侧栏/主页/档案页/设备调试页等"渲染相关"的消费者只依赖本接口即可，不需要拿到运行时工厂。
    /// </summary>
    public interface IModuleUiContribution
    {
        // ===== 主页：默认共享，特殊模块可重写 =====

        /// <summary>自定义主页 VM 类型；null = 用宿主共享默认主页（常规模块）</summary>
        Type? StationViewModelType { get; }

        /// <summary>
        /// 主页与设备调试页「一行最多几个工位」的声明值（默认 4）。
        /// 同一测试类型占满整页时按本值排布；混合测试类型的调试页统一按 4 封顶。
        /// </summary>
        int HomeStationColumns => 4;

        /// <summary>
        /// 设备调试页「一行最多几个工位」（默认跟随 <see cref="HomeStationColumns"/>）。
        /// 调试卡片内容比主页结果列表稠密，内容重的模块可单独声明更少的列数换取横向空间。
        /// </summary>
        int DeviceDebugColumns => HomeStationColumns;

        /// <summary>创建自定义主页 VM；返回 null → 宿主构造共享默认 StationViewModel。
        /// 两层契约（C4/G5-3）：只接受 <see cref="IStationRuntime"/>，不再泄露 Station 实体。</summary>
        object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services);

        /// <summary>需求6：模块自有页面（含设备调试页）</summary>
        IReadOnlyList<ModulePageDescriptor> Pages { get; }

        /// <summary>需求2：模块档案段编辑器（无则档案页仅编辑通用段 + 数据链）</summary>
        ProfileSectionEditorDescriptor? ProfileSectionEditor { get; }

        /// <summary>自有页面与自定义主页的隐式 DataTemplate 字典（用默认主页的模块可不提供主页模板）</summary>
        Uri? ResourceDictionaryUri { get; }

        // ===== 设备调试工位卡片贡献（宿主统一页聚合，模块贡献整张卡片）=====

        /// <summary>是否提供设备调试工位卡片（默认无，旧模块零改动仍可编译）</summary>
        bool SupportsDeviceDebug => false;

        /// <summary>
        /// 为一个工位创建设备调试卡片 VM（实现 <see cref="IDeviceDebugStationPanel"/>）。
        /// <paramref name="runtime"/> 非本模块或不支持时返回 null。卡片依赖经
        /// <paramref name="services"/> 解析（宿主传组合根 IServiceProvider）。
        /// </summary>
        IDeviceDebugStationPanel? CreateDeviceDebugPanel(IStationRuntime runtime, IServiceProvider services) => null;

        // ===== 主页顶部实时通道读数卡片（宿主共享主页渲染两行读数）=====

        /// <summary>
        /// 创建主页顶部「实时通道读数」卡片的数据来源（默认 null = 不显示卡片，旧模块零改动）。
        /// 读数须与「设备调试」页同源（采集器实时快照 + 同一套通道显示名/单位解析）；
        /// 宿主共享主页只负责渲染两行「标签 + 值」，不解释模块硬件。
        /// </summary>
        /// <param name="runtime">工位运行时（非本模块返回 null）</param>
        /// <param name="services">宿主组合根服务提供者（读数来源按需解析共享依赖）</param>
        IStationChannelReadout? CreateStationChannelReadout(IStationRuntime runtime, IServiceProvider services) => null;

        // ===== 需求4：工位设置面板贡献（宿主硬件设置页按工位绑定模块渲染）=====

        /// <summary>
        /// 模块专属工位设置面板描述符（默认 null = 回退宿主默认硬件绑定面板，旧模块零改动）。
        /// 只声明类型，供 UI 侧预判/诊断；实例化走 <see cref="CreateStationSettingsPanel"/>。
        /// </summary>
        StationSettingsPanelDescriptor? StationSettingsPanel => null;

        /// <summary>
        /// 创建本模块的工位设置面板实例（实现 <see cref="IStationSettingsPanel"/>）。
        /// 返回 null → 宿主回退默认硬件绑定面板（与改造前完全一致）。
        /// </summary>
        /// <param name="hardware">宿主工位行硬件绑定面（面板据此渲染通用硬件行）</param>
        /// <param name="services">宿主组合根服务提供者（面板按需解析共享依赖）</param>
        object? CreateStationSettingsPanel(IStationHardwareBinding hardware, IServiceProvider services) => null;

        // ===== 需求4：硬件实例参数面板贡献（宿主硬件设置页按硬件实例渲染）=====

        /// <summary>
        /// 创建某个硬件实例的参数面板（实现 <see cref="IHardwareParametersPanel"/>）。
        /// 返回 null → 宿主不渲染参数区（旧模块/非本模块硬件类型零改动）。
        /// 面板的 ViewModel 类型由模块 UI 资源字典的隐式 DataTemplate 渲染，
        /// 宿主只经契约渲染，**不引用模块类型**（无 #if 分支也能编译）。
        /// </summary>
        /// <param name="hardwareCategory">硬件类别名（<c>HardwareCategory</c> 的枚举名，如 "ServoPress"）</param>
        /// <param name="typeId">硬件实例类型标识（插件描述符 TypeId）</param>
        /// <param name="services">宿主组合根服务提供者（面板按需解析共享依赖）</param>
        IHardwareParametersPanel? CreateHardwareParametersPanel(
            string hardwareCategory, string typeId, IServiceProvider services) => null;

        /// <summary>
        /// 本模块是否贡献 UI（可选护栏，默认由各 UI 成员推导，无需实现方显式提供）。
        /// 宿主在合并模块 UI 资源字典/解析 UI 程序集前可先判此标志，对完全不贡献 UI 的模块
        /// 短路跳过其 UI 加载——模块数增长时保护首屏。实现方可按需显式覆盖。
        /// </summary>
        bool ContributesUi =>
            Pages.Count > 0
            || StationViewModelType is not null
            || ProfileSectionEditor is not null
            || ResourceDictionaryUri is not null
            || StationSettingsPanel is not null
            || SupportsDeviceDebug;
    }

    /// <summary>
    /// 模块服务贡献面（G6-7 · A2）：**声明式**贡献 DI 注册，模块不再直接操作容器。
    /// 旧 `RegisterServices(IServiceCollection)` 与 `RegisterStationServices(request, IServiceCollection)`
    /// 把活的容器交给模块的写法已移除；改为模块返回 <see cref="ServiceDescriptor"/> 清单，
    /// 由宿主把清单转写进真正的组合根 / 每工位状态容器。契约面因此不再出现 IServiceCollection。
    ///
    /// 迁移写法：模块照常在一次性服务集合上调用自己的 `AddXxxSystem()` 扩展，再返回其描述符内容
    /// （描述符可原样转投宿主集合），语义与旧路径逐字一致。
    /// </summary>
    public interface IModuleServiceRegistrar
    {
        /// <summary>贡献要登记进组合根的模块自有服务描述符（状态机工厂/上下文等）；宿主负责 Add 进真实集合。</summary>
        IEnumerable<ServiceDescriptor> ContributeServices();

        /// <summary>
        /// 工位状态服务贡献段（承接 G7-7 两段式：先收集、后建容器）：返回「每工位一份」的状态描述符
        /// （如把工位上下文登记为 Scoped）。工厂可在闭包中捕获 <see cref="StationRuntimeRequest.RootServices"/>
        /// 解析根单例；宿主把返回的描述符 Add 进本工位服务集合后再 Build 出工位状态容器，
        /// 将其 provider 回填 <see cref="StationRuntimeRequest.StateServices"/>，再调用
        /// <see cref="IModuleRuntimeFactory.CreateStationRuntime"/>。
        /// 默认空集合 = 不携带工位级服务（旧模块零改动，行为与改造前一致）。
        /// </summary>
        /// <param name="request">工位请求（RootServices 已就绪）</param>
        IEnumerable<ServiceDescriptor> ContributeStationServices(StationRuntimeRequest request) => [];
    }

    /// <summary>
    /// 模块运行时装配面：按请求创建工位运行时、数据链源与默认图、PLC 地址表工厂。
    /// G6-7（A2）后 DI 注册已迁出本面到 <see cref="IModuleServiceRegistrar"/>，本面不再出现 IServiceCollection。
    /// 编排层（`StationOrchestrator`/`HardwareBootstrapService`）与图编辑器数据链源候选只依赖本接口，
    /// 与 UI 无关的启动路径可绕开 UI 贡献面。
    /// </summary>
    public interface IModuleRuntimeFactory
    {
        /// <summary>按请求创建工位运行时（包装模块的状态机工厂）</summary>
        IStationRuntime CreateStationRuntime(StationRuntimeRequest request);

        // ===== 数据链数据源声明（需求2 核心差异：各模块数据源不同）=====

        /// <summary>模块可用数据源键（如 Go/Back/Total 或 Go1/Go2/Back）</summary>
        IReadOnlyList<DataSourceDescriptor> DataSources { get; }

        /// <summary>按 <see cref="DataSources"/> 生成默认数据链图（取代硬编码 CreateDefaultGraph）</summary>
        ProcessingGraphDefinition CreateDefaultGraph();

        /// <summary>
        /// PLC 地址表工厂（可选，默认 null = 不声明地址权限，读写不受网关限制，旧模块零改动）。
        /// 入参为工位号（从 1 开始），产出该工位地址→读写权限的固定声明表；
        /// 权限是模块代码内属性，不进档案、不受用户/角色配置影响。
        /// </summary>
        Func<int, IPlcAddressTable>? AddressTableFactory => null;
    }

    /// <summary>
    /// 模块老程序导入贡献面（ITestModuleDescriptor 第七面）：声明本模块对应老程序的
    /// <c>ArchiveTestType</c> 编号映射。
    /// <para>
    /// 老程序各工程独立演进，同一编号在不同老程序里含义不同（扭力 24 = 回程凹拐点，
    /// 虚位 24 = 去程 Y 平均值），故映射表必须由模块自己声明、导入时按档案所属模块取表；
    /// 新增测试模块只需在描述符里覆盖本属性，框架侧零改动。
    /// </para>
    /// </summary>
    public interface IModuleLegacyImportContribution
    {
        /// <summary>
        /// 本模块老程序档案的测试类型映射表。
        /// <para>
        /// 返回 null = <b>本模块未声明</b>：创建数据链向导会<b>拒绝导入老档案</b>并提示
        /// （导入/新增测试项/预检/生成四处均拦截），绝不回落到别人的表。
        /// 宁可一开始就报“不支持”，也不能猜错表——猜错的结果是档案能导入、编号也对得上，
        /// 但回程项被建成去程链，现场几乎无法归因。
        /// </para>
        /// <para>
        /// 因此：需要导入老程序档案的模块必须覆盖本属性（老程序各工程编号重叠且语义不同）；
        /// 没有老程序档案来源的新模块保持 null 即可（天然不支持导入）。
        /// </para>
        /// </summary>
        LegacyTestTypeMapping? LegacyImportMapping => null;
    }

    /// <summary>
    /// 模块持久化贡献提供者（ITestModuleDescriptor 第五面）。
    /// </summary>
    public interface IModulePersistenceContributionProvider
    {
        /// <summary>
        /// 获取模块的持久化贡献声明。
        /// 返回 null = 使用框架全套默认行为（向后兼容）。
        /// </summary>
        IModulePersistenceContribution? PersistenceContribution => null;
    }

    /// <summary>
    /// 测试模块描述符（注册契约 · 聚合 marker）。仿照已验证的硬件插件描述符模式：
    /// 每个测试模块提供一个描述符实例，向宿主声明标识、能力、档案段、数据源、
    /// 运行时工厂与 UI 贡献；宿主在组合根集中登记全部描述符。
    ///
    /// G6-6/G6-7 契约分层后本接口只做聚合，自身不再声明成员；宿主/消费者按角色依赖具体分面：
    /// <see cref="IModuleIdentity"/>、<see cref="IModuleUiContribution"/>、<see cref="IModuleRuntimeFactory"/>、
    /// <see cref="IModuleServiceRegistrar"/>、<see cref="IModulePersistenceContributionProvider"/>、
    /// <see cref="IModuleUploadContributionProvider"/>、<see cref="IModuleLegacyImportContribution"/>、
    /// <see cref="Integration.IModuleIntegrationContribution"/>。
    /// 保留 marker 是为向后兼容：既有 descriptor 实现与整包依赖方零改动；新代码可优先依赖窄面。
    /// </summary>
    public interface ITestModuleDescriptor : IModuleIdentity, IModuleUiContribution, IModuleRuntimeFactory, IModuleServiceRegistrar, IModulePersistenceContributionProvider, IModuleUploadContributionProvider, IModuleLegacyImportContribution, Integration.IModuleIntegrationContribution
    {
    }

    /// <summary>
    /// 创建工位运行时的请求参数（由编排层组装；服务源分两级，见
    /// <see cref="IModuleServiceRegistrar.ContributeStationServices"/>）。
    /// </summary>
    /// <param name="StationName">工位名称</param>
    /// <param name="StationNumber">工位序号</param>
    /// <param name="ProfileName">初始档案名（可空）</param>
    /// <param name="CollectorBinding">采集器通道绑定（可空：无采集器工位）</param>
    /// <param name="PlcClientName">PLC 客户端逻辑名（可空：无 PLC 工位）</param>
    /// <param name="InstrumentName">工位绑定的仪器实例名（可空：无仪器工位/未绑定；模块据此按名解析本工位仪器）</param>
    /// <param name="ServoPressName">工位绑定的伺服压机实例名（可空：无压机工位/未绑定；模块据此从硬件注册表取压机设备）</param>
    /// <param name="AndroidDeviceName">工位显式绑定的 Android 设备实例名（可空：未绑定；模块只按此名称解析，不自动选首台）</param>
    public sealed record StationRuntimeRequest(
        string StationName,
        int StationNumber,
        string? ProfileName,
        StationCollectorBinding? CollectorBinding,
        string? PlcClientName,
        string? InstrumentName,
        string? ServoPressName = null,
        string? AndroidDeviceName = null)
    {
        /// <summary>
        /// 本工位根服务源（从根容器派生的工位 scope 的 provider）：根单例（各工厂/管理器）统一由此解析。
        /// 注册段与解析段均可用。
        /// </summary>
        public required IServiceProvider RootServices { get; init; }

        /// <summary>
        /// 本工位状态容器的服务提供者（由注册段登记的工位级服务 Build 而成）。
        /// 模块未登记工位级服务时，编排层回填为 <see cref="RootServices"/> 同一实例（行为等价）。
        /// </summary>
        public IServiceProvider? StateServices { get; set; }

        /// <summary>
        /// 工位模块专属设置段原文（<c>StationHardwareConfig.ModuleSectionJson</c>；宿主不解析）。
        /// 模块在 CreateStationRuntime 中按自身类型反序列化；null/空 = 使用模块默认。
        /// </summary>
        public string? ModuleSectionJson { get; init; }

        /// <summary>
        /// 取工位状态容器提供者（尚未回填即访问视为编排时序错误：模块写了 ContributeStationServices
        /// 但宿主未走两段式装配）。
        /// </summary>
        /// <exception cref="InvalidOperationException">工位状态容器尚未建立</exception>
        public IServiceProvider RequireStateServices() =>
            StateServices ?? throw new InvalidOperationException(
                $"工位 {StationName} 的状态容器尚未建立：须在 CreateStationRuntime 阶段访问（注册段内不可解析工位级服务）");
    }

    /// <summary>
    /// 模块自有页面描述符（贡献到侧栏导航）。
    /// </summary>
    /// <param name="MenuGroupKey">侧栏分组键（同组模块页聚合）</param>
    /// <param name="MenuHeaderResKey">分组标题国际化资源键</param>
    /// <param name="Icon">侧栏图标（SideBarIconFont + "\uXXXX" 转义）</param>
    /// <param name="ViewType">页面 View 类型</param>
    /// <param name="ViewModelType">页面 ViewModel 类型</param>
    /// <param name="Order">组内排序号</param>
    /// <param name="Permission">所需权限（null = 登录即可见）</param>
    public sealed record ModulePageDescriptor(
        string MenuGroupKey,
        string MenuHeaderResKey,
        string Icon,
        Type ViewType,
        Type ViewModelType,
        int Order,
        PermissionType? Permission);

    /// <summary>
    /// 模块档案段编辑器描述符（档案设置页按档案 ModuleId 渲染）。
    /// </summary>
    /// <param name="ViewType">档案段编辑 View 类型</param>
    /// <param name="ViewModelType">档案段编辑 ViewModel 类型</param>
    public sealed record ProfileSectionEditorDescriptor(Type ViewType, Type ViewModelType);

    /// <summary>
    /// 模块档案段编辑器契约：宿主档案页按选中档案 <c>ModuleId</c> 解析描述符
    /// <see cref="IModuleUiContribution.ProfileSectionEditor"/>，反射创建其 ViewModel 并转成本接口，
    /// 载入待编辑段实例后交 <c>ContentControl</c> 渲染。编辑器直接读写所载入的段实例，
    /// 宿主仅经 <see cref="Section"/> 取回，无需认识模块私有字段类型（依赖倒置）。
    /// </summary>
    public interface IProfileSectionEditor
    {
        /// <summary>
        /// 载入待编辑档案段（<c>null</c> 时编辑器自建默认段）。
        /// </summary>
        /// <param name="section">档案现有段实例（可空）</param>
        /// <param name="changed">字段变更回调（宿主借此标脏；宿主负责装载期抑制）</param>
        void Load(IModuleProfileSection? section, Action changed);

        /// <summary>编辑结果档案段实例（宿主写回 <c>profile.ModuleSection</c>）</summary>
        IModuleProfileSection? Section { get; }

        /// <summary>
        /// 把老档案里支持的测试参数同步进当前段（向导导入老档案时由宿主调用）。
        /// 默认不实现：未声明该能力的模块导入老档案时只建数据链、不动测试参数。
        /// </summary>
        /// <param name="parameters">已解析的老档案测试参数（扭力/虚位两工程同名字段）</param>
        /// <returns>true = 至少写入了本模块支持的字段；false = 本模块不支持/未写入</returns>
        bool ImportLegacyTestParameters(LegacyArchiveTestParameters parameters) => false;

        /// <summary>
        /// 宿主在 <see cref="Load"/> 后注入只读运行时环境（当前登录用户名、程序版本），
        /// 供档案内需要自动填充的展示字段使用。默认不实现。
        /// </summary>
        /// <param name="operatorName">当前登录用户名（未登录为空串）</param>
        /// <param name="softwareVersion">当前程序版本</param>
        void ApplyRuntimeContext(string operatorName, string softwareVersion) { }

        /// <summary>
        /// 档案保存前的准备动作（如确保模块自管的输出目录存在）。默认不实现。
        /// </summary>
        void OnBeforeSave() { }
    }

    /// <summary>
    /// 数据链数据源描述符（模块声明可用数据源键）。
    /// </summary>
    /// <param name="Key">数据源键（写入 Source 节点 InputKey，运行时曲线字典键）</param>
    /// <param name="DisplayNameResKey">显示名国际化资源键（无则回退 ARC_Curve{Key}）</param>
    /// <param name="DefaultColorHex">默认曲线颜色（"#RRGGBB"）</param>
    /// <param name="IsDefault">是否为默认数据源（新建源节点默认选中）</param>
    /// <param name="Kind">数据源产出类型：Curve=曲线（默认，兼容旧模块）；Value=标量稳态值；其余类型暂不支持</param>
    public sealed record DataSourceDescriptor(string Key, string DisplayNameResKey, string DefaultColorHex, bool IsDefault, DataKind Kind = DataKind.Curve);
}
