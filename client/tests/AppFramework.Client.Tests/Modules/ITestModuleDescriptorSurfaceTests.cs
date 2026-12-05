// ============================================================================
//  文件：ITestModuleDescriptorSurfaceTests.cs
//  说明：G6-6/G6-7 契约分层的结构护栏（阶段 A 里程碑 + 阶段 2 持久化扩展）。
//        把原 18 成员的 ITestModuleDescriptor 按角色拆为五面 + marker 聚合后，
//        本用例锁定契约面的形状，防止后续重构"顺手把成员加回 marker / 面归属放错 /
//        两面重复声明"这类退化：
//          ① marker 只聚合五面、自身不声明任何成员（向后兼容靠接口继承自动满足）；
//          ② 五面各自成员集合精确匹配（多一个/少一个都红）；
//          ③ 五面成员两两互斥（同一成员不得同时出现在两面）；
//          ④ 一个实现 marker 的具体 descriptor 可被 `is` 分派到每一面（消费者收窄依赖的前提）。
//        G6-7（A2）：DI 注册从 IModuleRuntimeFactory 的 IServiceCollection 命令式
//        拆到 IModuleServiceRegistrar 的声明式贡献（返回 ServiceDescriptor），本用例同步锁死形状。
//        阶段 2 持久化扩展：新增第五面 IModulePersistenceContributionProvider（1 成员：
//        PersistenceContribution，默认 null = 框架全量行为），本用例同步锁死形状。
//        需求2 上传编排扩展：新增第六面 IModuleUploadContributionProvider（1 成员：
//        UploadContribution，默认 null = 框架全量上传行为），本用例同步锁死形状。
//        需求4 工位设置下沉：UI 面从 8 成员扩到 10 成员（新增 StationSettingsPanel /
//        CreateStationSettingsPanel，默认 null = 宿主回退默认硬件绑定面板），本用例同步锁死形状。
//        主页通道读数卡：UI 面从 10 成员扩到 11 成员（新增 CreateStationChannelReadout，
//        默认 null = 宿主不显示卡片），本用例同步锁死形状。
//        需求4 参数下沉硬件实例：UI 面从 11 成员扩到 12 成员（新增
//        CreateHardwareParametersPanel，默认 null = 宿主不显示参数区），本用例同步锁死形状。
//        主页/调试页列数声明：UI 面从 12 成员扩到 13 成员（新增 HomeStationColumns，
//        默认 4 = 同类型占满整页，混合类型调试页统一按 4 封顶），本用例同步锁死形状。
//        老档案导入映射下沉模块：新增第七面 IModuleLegacyImportContribution（1 成员：
//        LegacyImportMapping，默认 null = 框架默认表），本用例同步锁死形状。
//        外部接口模块绑定：新增第八面 IModuleIntegrationContribution（1 成员：
//        IntegrationBindings，默认空 = 模块未声明任何外部接口绑定），本用例同步锁死形状。
//        纯反射、不触碰硬件/UI，属本地确定性单测（G1-7）。
// ============================================================================

using System.Reflection;
using AppFramework.Data.Processing.Models;
using AppFramework.Module;
using AppFramework.Module.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Client.Tests.Modules;

/// <summary>
/// <see cref="ITestModuleDescriptor"/> 八面分层（<see cref="IModuleIdentity"/> /
/// <see cref="IModuleUiContribution"/> / <see cref="IModuleRuntimeFactory"/> / <see cref="IModuleServiceRegistrar"/> /
/// <see cref="IModulePersistenceContributionProvider"/> / <see cref="IModuleUploadContributionProvider"/> /
/// <see cref="IModuleLegacyImportContribution"/> / <see cref="IModuleIntegrationContribution"/>）的结构断言。
/// </summary>
public sealed class ITestModuleDescriptorSurfaceTests
{
    // 只取接口自身声明的成员（DeclaredOnly），避免 marker 继承把别面成员混入单面统计。
    private const BindingFlags Declared = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private static SortedSet<string> MemberNames(Type interfaceType)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (PropertyInfo p in interfaceType.GetProperties(Declared))
        {
            names.Add(p.Name);
        }
        foreach (MethodInfo m in interfaceType.GetMethods(Declared))
        {
            // 过滤属性访问器（get_XXX / set_XXX）等合成方法，只留真实方法名。
            if (!m.IsSpecialName)
            {
                names.Add(m.Name);
            }
        }
        foreach (EventInfo e in interfaceType.GetEvents(Declared))
        {
            names.Add(e.Name);
        }
        return new SortedSet<string>(names, StringComparer.Ordinal);
    }

    [Fact]
    public void Marker_InheritsExactly_EightFacets()
    {
        Type[] inherited = typeof(ITestModuleDescriptor).GetInterfaces();

        Assert.Contains(typeof(IModuleIdentity), inherited);
        Assert.Contains(typeof(IModuleUiContribution), inherited);
        Assert.Contains(typeof(IModuleRuntimeFactory), inherited);
        Assert.Contains(typeof(IModuleServiceRegistrar), inherited);
        Assert.Contains(typeof(IModulePersistenceContributionProvider), inherited);
        Assert.Contains(typeof(IModuleUploadContributionProvider), inherited);
        Assert.Contains(typeof(IModuleLegacyImportContribution), inherited);
        Assert.Contains(typeof(IModuleIntegrationContribution), inherited);
        Assert.Equal(8, inherited.Length);
    }

    [Fact]
    public void Marker_DeclaresNoOwnMembers()
    {
        // marker 只做聚合：任何"顺手把成员加回 ITestModuleDescriptor"都应在此红。
        Assert.Empty(typeof(ITestModuleDescriptor).GetProperties(Declared));
        Assert.Empty(typeof(ITestModuleDescriptor).GetMethods(Declared));
        Assert.Empty(typeof(ITestModuleDescriptor).GetEvents(Declared));
    }

    [Fact]
    public void Facet_Identity_HasExactMetadataMembers()
    {
        Assert.Equal(
            new[] { "Capabilities", "DisplayNameKey", "ModuleId", "ProfileSectionType" },
            MemberNames(typeof(IModuleIdentity)));
    }

    [Fact]
    public void Facet_UiContribution_HasExactUiMembers()
    {
        Assert.Equal(
            new[]
            {
                "ContributesUi",
                "CreateDeviceDebugPanel",
                "CreateHardwareParametersPanel",
                "CreateStationChannelReadout",
                "CreateStationSettingsPanel",
                "CreateStationViewModel",
                "DeviceDebugColumns",
                "HomeStationColumns",
                "Pages",
                "ProfileSectionEditor",
                "ResourceDictionaryUri",
                "StationSettingsPanel",
                "StationViewModelType",
                "SupportsDeviceDebug",
            },
            MemberNames(typeof(IModuleUiContribution)));
    }

    [Fact]
    public void Facet_RuntimeFactory_HasExactAssemblyMembers()
    {
        // G6-7（A2）：注册方法已拆出本面（到 IModuleServiceRegistrar），本面只剩运行时装配 4 成员。
        Assert.Equal(
            new[]
            {
                "AddressTableFactory",
                "CreateDefaultGraph",
                "CreateStationRuntime",
                "DataSources",
            },
            MemberNames(typeof(IModuleRuntimeFactory)));
    }

    [Fact]
    public void Facet_ServiceRegistrar_HasExactDeclarativeMembers()
    {
        // G6-7（A2）：声明式服务贡献面——只含两个返回 ServiceDescriptor 清单的方法，不出现 IServiceCollection。
        Assert.Equal(
            new[]
            {
                "ContributeServices",
                "ContributeStationServices",
            },
            MemberNames(typeof(IModuleServiceRegistrar)));
    }

    [Fact]
    public void Facet_PersistenceContribution_HasExactDeclaredMembers()
    {
        // 阶段 2 持久化扩展：第五面只含一个贡献声明属性（默认 null = 框架全量行为）。
        Assert.Equal(
            new[] { "PersistenceContribution" },
            MemberNames(typeof(IModulePersistenceContributionProvider)));
    }

    [Fact]
    public void Facet_UploadContribution_HasExactDeclaredMembers()
    {
        // 需求2 上传编排扩展：第六面只含一个贡献声明属性（默认 null = 框架全量上传行为）。
        Assert.Equal(
            new[] { "UploadContribution" },
            MemberNames(typeof(IModuleUploadContributionProvider)));
    }

    [Fact]
    public void Facet_LegacyImportContribution_HasExactDeclaredMembers()
    {
        // 老档案导入映射下沉模块：第七面只含一个映射表声明属性（默认 null = 本模块未声明，
        // 创建数据链向导据此拒绝导入老档案并提示，不再回落任何默认表），
        // 新增测试模块覆盖它即可兼容新的老程序编号口径，框架侧无需改动。
        Assert.Equal(
            new[] { "LegacyImportMapping" },
            MemberNames(typeof(IModuleLegacyImportContribution)));
    }

    [Fact]
    public void Facet_LegacyImportContribution_DefaultIsUndeclared()
    {
        // 未覆盖的模块必须拿到 null（= 未声明），而不是某张默认表：
        // 向导把 null 当作「拒绝导入并提示」，一旦默认实现改成返回默认表，
        // 漏声明的模块就会静默按扭力表解码，现场表现为“类型选对了但结果对不上”。
        ITestModuleDescriptor undeclared = new FakeModuleDescriptor();
        Assert.Null(undeclared.LegacyImportMapping);
    }

    [Fact]
    public void Facet_IntegrationContribution_HasExactDeclaredMembers()
    {
        // 外部接口模块绑定：第八面只含一个绑定声明属性（默认为空 = 模块未声明任何外部接口绑定，
        // 扫码校验按未声明处理，不得由框架按 ModuleId 猜测）。
        Assert.Equal(
            new[] { "IntegrationBindings" },
            MemberNames(typeof(IModuleIntegrationContribution)));
    }

    [Fact]
    public void Facets_AreMutuallyDisjoint()
    {
        SortedSet<string> identity = MemberNames(typeof(IModuleIdentity));
        SortedSet<string> ui = MemberNames(typeof(IModuleUiContribution));
        SortedSet<string> factory = MemberNames(typeof(IModuleRuntimeFactory));
        SortedSet<string> registrar = MemberNames(typeof(IModuleServiceRegistrar));
        SortedSet<string> persistence = MemberNames(typeof(IModulePersistenceContributionProvider));
        SortedSet<string> upload = MemberNames(typeof(IModuleUploadContributionProvider));
        SortedSet<string> legacyImport = MemberNames(typeof(IModuleLegacyImportContribution));
        SortedSet<string> integration = MemberNames(typeof(IModuleIntegrationContribution));

        Assert.Empty(identity.Intersect(ui));
        Assert.Empty(identity.Intersect(factory));
        Assert.Empty(identity.Intersect(registrar));
        Assert.Empty(ui.Intersect(factory));
        Assert.Empty(ui.Intersect(registrar));
        Assert.Empty(factory.Intersect(registrar));
        Assert.Empty(identity.Intersect(persistence));
        Assert.Empty(ui.Intersect(persistence));
        Assert.Empty(factory.Intersect(persistence));
        Assert.Empty(registrar.Intersect(persistence));
        Assert.Empty(identity.Intersect(upload));
        Assert.Empty(ui.Intersect(upload));
        Assert.Empty(factory.Intersect(upload));
        Assert.Empty(registrar.Intersect(upload));
        Assert.Empty(persistence.Intersect(upload));
        Assert.Empty(identity.Intersect(legacyImport));
        Assert.Empty(ui.Intersect(legacyImport));
        Assert.Empty(factory.Intersect(legacyImport));
        Assert.Empty(registrar.Intersect(legacyImport));
        Assert.Empty(persistence.Intersect(legacyImport));
        Assert.Empty(upload.Intersect(legacyImport));
        Assert.Empty(identity.Intersect(integration));
        Assert.Empty(ui.Intersect(integration));
        Assert.Empty(factory.Intersect(integration));
        Assert.Empty(registrar.Intersect(integration));
        Assert.Empty(persistence.Intersect(integration));
        Assert.Empty(upload.Intersect(integration));
        Assert.Empty(legacyImport.Intersect(integration));
    }

    [Fact]
    public void Descriptor_ImplementingMarker_CanBeDispatchedToEachFacet()
    {
        // 向后兼容 + 消费者收窄前提：实现 marker 的具体 descriptor 可 `is` 分派到每一面。
        var descriptor = new FakeModuleDescriptor();

        Assert.IsAssignableFrom<IModuleIdentity>(descriptor);
        Assert.IsAssignableFrom<IModuleUiContribution>(descriptor);
        Assert.IsAssignableFrom<IModuleRuntimeFactory>(descriptor);
        Assert.IsAssignableFrom<IModuleServiceRegistrar>(descriptor);
        Assert.IsAssignableFrom<IModulePersistenceContributionProvider>(descriptor);
        Assert.IsAssignableFrom<IModuleUploadContributionProvider>(descriptor);
        Assert.IsAssignableFrom<IModuleLegacyImportContribution>(descriptor);
        Assert.IsAssignableFrom<IModuleIntegrationContribution>(descriptor);
        Assert.IsAssignableFrom<ITestModuleDescriptor>(descriptor);
    }

    /// <summary>
    /// 最小 marker 实现：仅补齐各必需面的成员（PersistenceContribution/UploadContribution/
    /// LegacyImportMapping 等 DIM 成员走默认实现），
    /// 用于验证 marker 聚合的可实例化性与分派性，不参与生产路径。
    /// </summary>
    private sealed class FakeModuleDescriptor : ITestModuleDescriptor
    {
        public string ModuleId => "Fake";
        public string DisplayNameKey => "MOD_Fake";
        public ModuleCapabilities Capabilities { get; } = new();
        public Type ProfileSectionType => typeof(object);

        public Type? StationViewModelType => null;
        public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services) => null;
        public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];
        public ProfileSectionEditorDescriptor? ProfileSectionEditor => null;
        public Uri? ResourceDictionaryUri => null;

        public IEnumerable<ServiceDescriptor> ContributeServices() => [];

        public IStationRuntime CreateStationRuntime(StationRuntimeRequest request) =>
            throw new NotImplementedException();

        public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = [];
        public ProcessingGraphDefinition CreateDefaultGraph() => new();
    }
}
