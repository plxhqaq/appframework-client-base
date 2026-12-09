using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module;
using AppFramework.Module.Integration;
using AppFramework.Module.InsulationResistance;
using AppFramework.Module.InsulationResistance.Extensions;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Protocol;
using AppFramework.Module.InsulationResistance.Testing;
using AppFramework.Module.InsulationResistance.UI.ViewModels;
using AppFramework.Module.InsulationResistance.UI.Views;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.InsulationResistance.UI;

/// <summary>绝缘电阻模块入口；固定 5V，未确认真实安全夹具时禁止测试。</summary>
[TestModule("InsulationResistance", Order = 4)]
public sealed class InsulationResistanceModuleDescriptor : ITestModuleDescriptor
{
    private static readonly InsulationResistanceDefinition TestDefinition = InsulationResistanceDefinition.Instance;

    public string ModuleId => TestDefinition.ModuleId;
    public string DisplayNameKey => TestDefinition.DisplayNameKey;
    public Type ProfileSectionType => typeof(InsulationResistanceProfileSection);
    public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = [];
    public ProcessingGraphDefinition CreateDefaultGraph() => new();

    /// <summary>PLC 地址权限表按工位发布（地址来自子站 AddressStart），供 PLC 设备功能页调试。</summary>
    public Func<int, IPlcAddressTable>? AddressTableFactory => InsulationResistancePlcAddressTables.Create;
    public IModulePersistenceContribution? PersistenceContribution => null;
    public IModuleUploadContribution? UploadContribution => MesRelayOnlyUploadContribution.Instance;

    /// <summary>电阻家族只走 MesRelay：开工检查（校验）+ 完工上传，上传独占。</summary>
    public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
        [new(IntegrationEndpointIds.MesRelay, IntegrationUse.PreTestValidation | IntegrationUse.ResultUpload, UploadExclusive: true)];
    public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];
    public Type? StationViewModelType => typeof(InsulationResistanceStationViewModel);
    public bool SupportsDeviceDebug => true;
    public ProfileSectionEditorDescriptor? ProfileSectionEditor => new(
        typeof(InsulationResistanceProfileSectionEditorView),
        typeof(InsulationResistanceProfileSectionEditorViewModel));
    public StationSettingsPanelDescriptor? StationSettingsPanel => new(
        typeof(InsulationResistanceStationSettingsPanelView),
        typeof(InsulationResistanceStationSettingsPanelViewModel));
    public Uri? ResourceDictionaryUri => new(
        "pack://application:,,,/AppFramework.Module.InsulationResistance.UI;component/InsulationResistanceModuleResourceDictionary.xaml",
        UriKind.Absolute);
    public ModuleCapabilities Capabilities { get; } = new()
    {
        AllowedCollectorTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        AllowedPlcTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            HardwareDeviceTypes.KeyenceMc,
            HardwareDeviceTypes.ModbusTcp,
            HardwareDeviceTypes.ModbusRtu
        },
        AllowedScanTypeIds = null,
        AllowedInstrumentTypeIds = new HashSet<string>(TestDefinition.SupportedInstrumentTypeIds, StringComparer.OrdinalIgnoreCase),
        Channels = [],
    };

    public IEnumerable<ServiceDescriptor> ContributeServices()
    {
        ServiceCollection services = new();
        services.AddInsulationResistanceSystem(TestDefinition, provider =>
            new InsulationResistanceEngineDispatcher(
                new Keithley2602InsulationEngine(provider.GetService<IInsulationSafetyFixture>()),
                new Th2690InsulationEngine()));
        return services;
    }

    public IEnumerable<ServiceDescriptor> ContributeStationServices(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServiceCollection services = new();
        services.AddKeyedScoped<InsulationResistanceContext>(ModuleId, (_, _) =>
            request.RootServices.GetRequiredKeyedService<InsulationResistanceStateMachineFactory>(ModuleId)
                .CreateStationContext(request));
        return services;
    }

    public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        InsulationResistanceContext context = request.RequireStateServices()
            .GetRequiredKeyedService<InsulationResistanceContext>(ModuleId);
        request.RootServices.GetRequiredKeyedService<InsulationResistanceStateMachineFactory>(ModuleId)
            .CreateMachine(context);
        return context;
    }

    public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);
        if (runtime is not InsulationResistanceContext context || context.ModuleId != ModuleId) return null;
        return new InsulationResistanceStationViewModel(context,
            services.GetRequiredService<IProfileManager>(),
            services.GetRequiredService<ITestResultPersistenceService>(),
            services.GetRequiredService<INotificationService>(),
            services.GetRequiredService<SysSharedResources>(),
            services.GetService<ResultUploadPayloadAssembler>(),
            services.GetService<ResultUploadDispatcher>(),
            services.GetService<UploadPlanProvider>());
    }

    public IDeviceDebugStationPanel? CreateDeviceDebugPanel(IStationRuntime runtime, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);
        if (runtime is not InsulationResistanceContext context || context.ModuleId != ModuleId) return null;
        return new InsulationResistanceDebugPanelViewModel(context,
            services.GetRequiredService<InstrumentCommandCoordinator>());
    }

    public object? CreateStationSettingsPanel(IStationHardwareBinding hardware, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        return new InsulationResistanceStationSettingsPanelViewModel();
    }
}
