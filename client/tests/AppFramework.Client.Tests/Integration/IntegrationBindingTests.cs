// ============================================================================
//  文件：IntegrationBindingTests.cs
//  说明：模块集成绑定（第八面）与按绑定路由的测试前校验护栏。
//
//  锁四件事：
//    ① 未注册/未声明的模块没有任何绑定，绝不回退到别的模块的端点；
//    ② 校验端点只由模块声明：RightWiper 只走 Mes，电阻家族只走 MesRelay；
//    ③ 未声明校验用途的模块不执行外部校验（不隐式匹配全局校验器）；
//    ④ 声明了端点却没有校验实现时 fail-closed，ModuleId 自动注入请求。
// ============================================================================

using AppFramework.Data.Processing.Models;
using AppFramework.Module;
using AppFramework.Module.Integration;
using AppFramework.Services.Integration;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Client.Tests.Integration;

/// <summary><see cref="IntegrationBindingResolver"/> 与 <see cref="ModuleScopedPreTestValidation"/> 的绑定路由。</summary>
public sealed class IntegrationBindingTests
{
    [Fact]
    public void Resolver_UnknownModule_HasNoBindings()
    {
        IntegrationBindingResolver resolver = CreateResolver(
            new FakeModuleDescriptor("ModA", [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)]));

        Assert.Empty(resolver.GetBindings("Other"));
        Assert.Empty(resolver.GetBindings(null));
        Assert.Empty(resolver.GetEndpointIds("Other", IntegrationUse.PreTestValidation));
    }

    [Fact]
    public void Resolver_FiltersEndpointsByUse()
    {
        IntegrationBindingResolver resolver = CreateResolver(
            new FakeModuleDescriptor("RightWiperMotor", [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)]));

        Assert.Equal(
            [IntegrationEndpointIds.Mes],
            resolver.GetEndpointIds("RightWiperMotor", IntegrationUse.PreTestValidation));
        Assert.Empty(resolver.GetEndpointIds("RightWiperMotor", IntegrationUse.ResultUpload));
    }

    [Fact]
    public void Resolver_GetModuleIds_KeepsRegistryOrder()
    {
        IntegrationBindingResolver resolver = CreateResolver(
            new FakeModuleDescriptor("InternalResistance", [new(IntegrationEndpointIds.MesRelay, IntegrationUse.ResultUpload, true)]),
            new FakeModuleDescriptor("InsulationResistance", [new(IntegrationEndpointIds.MesRelay, IntegrationUse.ResultUpload, true)]),
            new FakeModuleDescriptor("RightWiperMotor", [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)]));

        Assert.Equal(
            ["InternalResistance", "InsulationResistance"],
            resolver.GetModuleIds(IntegrationEndpointIds.MesRelay, IntegrationUse.ResultUpload));
    }

    [Fact]
    public async Task Validation_ModuleWithoutValidationBinding_PermitsWithoutCallingValidators()
    {
        StubValidator mes = new(IntegrationEndpointIds.Mes, PreTestValidationResult.Permit("MES"));
        StubValidator relay = new(IntegrationEndpointIds.MesRelay, PreTestValidationResult.Permit("MES_RELAY"));
        ModuleScopedPreTestValidation validation = CreateValidation(
            [new FakeModuleDescriptor("UploadOnly", [new(IntegrationEndpointIds.Mes, IntegrationUse.ResultUpload)])],
            mes,
            relay);

        string? rejection = await validation.ValidateAsync("SN-001", 1, "工位一", "UploadOnly");

        Assert.Null(rejection);
        Assert.Equal(0, mes.Calls);
        Assert.Equal(0, relay.Calls);
    }

    [Fact]
    public async Task Validation_RightWiperStyleModule_RunsOnlyDeclaredMesValidator()
    {
        StubValidator mes = new(IntegrationEndpointIds.Mes, PreTestValidationResult.Permit("MES"));
        StubValidator relay = new(IntegrationEndpointIds.MesRelay, PreTestValidationResult.Permit("MES_RELAY"));
        ModuleScopedPreTestValidation validation = CreateValidation(
            [new FakeModuleDescriptor("RightWiperMotor", [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)])],
            mes,
            relay);

        string? rejection = await validation.ValidateAsync("SN-001", 1, "工位一", "RightWiperMotor");

        Assert.Null(rejection);
        Assert.Equal(1, mes.Calls);
        Assert.Equal(0, relay.Calls);
        Assert.Equal("RightWiperMotor", mes.LastModuleId);
    }

    [Fact]
    public async Task Validation_ResistanceStyleModule_RunsOnlyMesRelayValidator()
    {
        StubValidator mes = new(IntegrationEndpointIds.Mes, PreTestValidationResult.Permit("MES"));
        StubValidator relay = new(IntegrationEndpointIds.MesRelay, PreTestValidationResult.Permit("MES_RELAY"));
        ModuleScopedPreTestValidation validation = CreateValidation(
            [new FakeModuleDescriptor("InsulationResistance",
                [new(IntegrationEndpointIds.MesRelay, IntegrationUse.PreTestValidation | IntegrationUse.ResultUpload, true)])],
            mes,
            relay);

        string? rejection = await validation.ValidateAsync("SN-001", 1, "工位一", "InsulationResistance");

        Assert.Null(rejection);
        Assert.Equal(0, mes.Calls);
        Assert.Equal(1, relay.Calls);
    }

    [Fact]
    public async Task Validation_DeclaredEndpointWithoutValidator_FailsClosed()
    {
        StubValidator relay = new(IntegrationEndpointIds.MesRelay, PreTestValidationResult.Permit("MES_RELAY"));
        ModuleScopedPreTestValidation validation = CreateValidation(
            [new FakeModuleDescriptor("RightWiperMotor", [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)])],
            relay);

        string? rejection = await validation.ValidateAsync("SN-001", 1, "工位一", "RightWiperMotor");

        Assert.NotNull(rejection);
        Assert.Contains(IntegrationEndpointIds.Mes, rejection, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Validation_Rejection_UsesValidatorPrefix()
    {
        StubValidator mes = new(
            IntegrationEndpointIds.Mes,
            PreTestValidationResult.Reject("MES", "MES_NG", "该序列号未过站"));
        ModuleScopedPreTestValidation validation = CreateValidation(
            [new FakeModuleDescriptor("RightWiperMotor", [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)])],
            mes);

        string? rejection = await validation.ValidateAsync("SN-001", 1, "工位一", "RightWiperMotor");

        Assert.Equal("MES: 该序列号未过站", rejection);
    }

    // ===== 辅助 =====

    private static IntegrationBindingResolver CreateResolver(params ITestModuleDescriptor[] modules) =>
        new(new TestModuleRegistry(modules));

    private static ModuleScopedPreTestValidation CreateValidation(
        ITestModuleDescriptor[] modules,
        params IPreTestValidator[] validators) =>
        new(CreateResolver(modules), validators);

    private sealed class StubValidator : IPreTestValidator, IIntegrationEndpointScopedValidator
    {
        private readonly PreTestValidationResult _result;

        public StubValidator(string endpointId, PreTestValidationResult result)
        {
            EndpointId = endpointId;
            _result = result;
        }

        public string EndpointId { get; }

        public string ValidatorId => _result.ValidatorId;

        public bool IsEnabled => true;

        public int Calls { get; private set; }

        public string? LastModuleId { get; private set; }

        public Task<PreTestValidationResult> ValidateAsync(
            PreTestValidationRequest request,
            CancellationToken cancellationToken = default)
        {
            Calls++;
            LastModuleId = request.ModuleId;
            return Task.FromResult(_result);
        }
    }

    private sealed class FakeModuleDescriptor : ITestModuleDescriptor
    {
        public FakeModuleDescriptor(string moduleId, IReadOnlyList<ModuleIntegrationBinding> bindings)
        {
            ModuleId = moduleId;
            IntegrationBindings = bindings;
        }

        public string ModuleId { get; }
        public string DisplayNameKey => "MOD_Fake";
        public ModuleCapabilities Capabilities { get; } = new();
        public Type ProfileSectionType => typeof(object);
        public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; }

        public IModuleUploadContribution? UploadContribution => null;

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
