// ============================================================================
//  文件：UploadPlanProviderTests.cs
//  说明：需求2（模块上传编排）解析器的护栏（纯内存，不触碰硬件/网络）。
//
//  锁四件事：
//    ① 模块未声明贡献（旧模块默认 null）→ 返回 null = 调用方走全量；
//    ② 模块声明贡献 → 原样返回其编排；
//    ③ 空编排（Channels 为空）→ 视同无编排，返回 null；
//    ④ 模块 BuildPlan 抛异常 → 只记 Warn 并返回 null（模块缺陷不得扩散到上传旁路）。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Extensions;
using AppFramework.Module;
using AppFramework.Module.Integration;
using AppFramework.Service.Persistence;
using AppFramework.Service.Upload;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Client.Tests.Upload;

/// <summary><see cref="UploadPlanProvider"/> 的模块贡献解析与异常隔离。</summary>
public sealed class UploadPlanProviderTests
{
    [Fact]
    public void Build_ModuleWithoutContribution_ReturnsNull()
    {
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor("ModA", upload: null));

        Assert.Null(provider.Build(Context("ModA"), new GraphExecutionResult()));
    }

    [Fact]
    public void Build_ModuleWithContribution_ReturnsItsPlan()
    {
        UploadPlan expected = new(
        [
            new UploadChannelPlan(UploadChannelIds.Mes, []),
        ]);
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor(
            "ModA", new FakeUploadContribution(_ => expected)));

        UploadPlan? actual = provider.Build(Context("ModA"), new GraphExecutionResult());

        Assert.Same(expected, actual);
    }

    [Fact]
    public void Build_EmptyPlan_IsTreatedAsNoPlan()
    {
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor(
            "ModA", new FakeUploadContribution(_ => UploadPlan.Empty)));

        Assert.Null(provider.Build(Context("ModA"), new GraphExecutionResult()));
    }

    [Fact]
    public void Build_ContributionThrows_IsIsolatedAndReturnsNull()
    {
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor(
            "ModA", new FakeUploadContribution(_ => throw new InvalidOperationException("模块编排缺陷"))));

        // 不得把异常抛给调用方：上传旁路必须继续按全量执行
        Assert.Null(provider.Build(Context("ModA"), new GraphExecutionResult()));
    }

#if BRANCH_FULL
    [Fact]
    public void Build_FourResistanceFamilyModules_AllowOnlyMesRelay()
    {
        string[] moduleIds =
        [
            "InternalResistance", "InsulationResistance", "Capacitance", "EcgResistance",
        ];
        UploadPlanProvider provider = CreateProvider(TestModules.All.ToArray());

        foreach (string moduleId in moduleIds)
        {
            UploadPlan? plan = provider.Build(Context(moduleId), new GraphExecutionResult());

            Assert.NotNull(plan);
            Assert.Equal(UploadChannelIds.MesRelay, Assert.Single(plan.AllowedChannelIds!));
            Assert.Equal(UploadChannelIds.MesRelay, Assert.Single(plan.Channels).ChannelId);
        }
    }
#endif

    [Fact]
    public void Build_RestrictedContributionThrows_KeepsFailClosedChannelPolicy()
    {
        FakeUploadContribution contribution = new(
            _ => throw new InvalidOperationException("模块编排缺陷"),
            [UploadChannelIds.MesRelay]);
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor("ModA", contribution));

        UploadPlan? plan = provider.Build(Context("ModA"), new GraphExecutionResult());

        Assert.NotNull(plan);
        Assert.Empty(plan.Channels);
        Assert.Equal(UploadChannelIds.MesRelay, Assert.Single(plan.AllowedChannelIds!));
    }

    [Fact]
    public void Build_RestrictedContributionReturnsNull_KeepsFailClosedChannelPolicy()
    {
        FakeUploadContribution contribution = new(_ => null, []);
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor("ModA", contribution));

        UploadPlan? plan = provider.Build(Context("ModA"), new GraphExecutionResult());

        Assert.NotNull(plan);
        Assert.Empty(plan.AllowedChannelIds!);
    }

    [Fact]
    public void Build_ExclusionOnlyPlan_DoesNotFallBackToFullUpload()
    {
        UploadPlan expected = new([]) { ExcludedChannelIds = [UploadChannelIds.MesRelay] };
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor(
            "ModA", new FakeUploadContribution(_ => expected)));

        Assert.Same(expected, provider.Build(Context("ModA"), new GraphExecutionResult()));
    }

    [Fact]
    public void Build_ExcludedContributionThrows_PreservesExclusionPolicy()
    {
        FakeUploadContribution contribution = new(
            _ => throw new InvalidOperationException("模块编排缺陷"),
            excludedChannelIds: [UploadChannelIds.MesRelay]);
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor("ModA", contribution));

        UploadPlan? plan = provider.Build(Context("ModA"), new GraphExecutionResult());

        Assert.NotNull(plan);
        Assert.Empty(plan.Channels);
        Assert.Equal(UploadChannelIds.MesRelay, Assert.Single(plan.ExcludedChannelIds));
    }

    [Fact]
    public void Build_UnknownModuleId_ReturnsNull()
    {
        UploadPlanProvider provider = CreateProvider(new FakeModuleDescriptor(
            "ModA", new FakeUploadContribution(_ => new UploadPlan([]))));

        Assert.Null(provider.Build(Context("Other"), new GraphExecutionResult()));
    }

    // ===== I3：按模块集成绑定收窄上传通道 =====

    [Fact]
    public void Build_ExclusiveBindingWithoutContribution_AllowsOnlyBoundChannel()
    {
        FakeModuleDescriptor module = new("ModA", upload: null,
            bindings: [new(IntegrationEndpointIds.MesRelay, IntegrationUse.ResultUpload, UploadExclusive: true)]);
        UploadPlanProvider provider = CreateProvider(module);

        UploadPlan? plan = provider.Build(Context("ModA"), new GraphExecutionResult());

        Assert.NotNull(plan);
        Assert.Empty(plan.Channels);
        Assert.Equal(UploadChannelIds.MesRelay, Assert.Single(plan.AllowedChannelIds!));
    }

    [Fact]
    public void Build_ExclusiveMesBinding_FiltersContributionToMesChannels()
    {
        UploadPlan contributionPlan = new(
        [
            new UploadChannelPlan(UploadChannelIds.Mes, []),
            new UploadChannelPlan(UploadChannelIds.IoT, []),
            new UploadChannelPlan(UploadChannelIds.MesSendValue, []),
        ]);
        FakeModuleDescriptor module = new("ModA", new FakeUploadContribution(_ => contributionPlan),
            bindings: [new(IntegrationEndpointIds.Mes, IntegrationUse.ResultUpload, UploadExclusive: true)]);
        UploadPlanProvider provider = CreateProvider(module);

        UploadPlan? plan = provider.Build(Context("ModA"), new GraphExecutionResult());

        Assert.NotNull(plan);
        Assert.Equal(
            new[] { UploadChannelIds.Mes, UploadChannelIds.MesSendValue },
            plan.AllowedChannelIds);
        Assert.Equal(
            new[] { UploadChannelIds.Mes, UploadChannelIds.MesSendValue },
            plan.Channels.Select(channel => channel.ChannelId));
    }

    [Fact]
    public void Build_PreTestValidationBinding_DoesNotConstrainUpload()
    {
        FakeModuleDescriptor module = new("ModA", upload: null,
            bindings: [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)]);
        UploadPlanProvider provider = CreateProvider(module);

        Assert.Null(provider.Build(Context("ModA"), new GraphExecutionResult()));
    }

    [Fact]
    public void Build_NonExclusiveResultUploadBinding_DoesNotConstrainUpload()
    {
        FakeModuleDescriptor module = new("ModA", upload: null,
            bindings: [new(IntegrationEndpointIds.Mes, IntegrationUse.ResultUpload)]);
        UploadPlanProvider provider = CreateProvider(module);

        Assert.Null(provider.Build(Context("ModA"), new GraphExecutionResult()));
    }

    // ===== 辅助 =====

    private static UploadPlanProvider CreateProvider(params ITestModuleDescriptor[] modules)
    {
        TestModuleRegistry registry = new(modules);
        return new UploadPlanProvider(registry, new UploadRouter(new IntegrationBindingResolver(registry)));
    }

    private static TestResultPersistenceContext Context(string moduleId) => new()
    {
        StationNumber = 1,
        StationName = "工位1",
        ModuleId = moduleId,
        FinishedAt = DateTime.Now,
        ExecutionResult = new GraphExecutionResult { IsEmptyCurve = false },
    };

    private sealed class FakeUploadContribution : IModuleUploadContribution
    {
        private readonly Func<UploadPlanInput, UploadPlan?> _build;

        public FakeUploadContribution(Func<UploadPlanInput, UploadPlan?> build,
            IReadOnlyList<string>? allowedChannelIds = null,
            IReadOnlyList<string>? excludedChannelIds = null)
        {
            _build = build;
            AllowedChannelIds = allowedChannelIds;
            ExcludedChannelIds = excludedChannelIds ?? [];
        }

        public IReadOnlyList<string>? AllowedChannelIds { get; }
        public IReadOnlyList<string> ExcludedChannelIds { get; }

        public UploadPlan? BuildPlan(UploadPlanInput input) => _build(input);
    }

    /// <summary>最小 descriptor（仅补齐各必需面成员；其余 DIM 走默认实现）。</summary>
    private sealed class FakeModuleDescriptor : ITestModuleDescriptor
    {
        public FakeModuleDescriptor(string moduleId, IModuleUploadContribution? upload,
            IReadOnlyList<ModuleIntegrationBinding>? bindings = null)
        {
            ModuleId = moduleId;
            UploadContribution = upload;
            IntegrationBindings = bindings ?? [];
        }

        public string ModuleId { get; }
        public string DisplayNameKey => "MOD_Fake";
        public ModuleCapabilities Capabilities { get; } = new();
        public Type ProfileSectionType => typeof(object);

        public IModuleUploadContribution? UploadContribution { get; }

        public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; }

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
