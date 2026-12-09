using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module;
using AppFramework.Module.Integration;
using AppFramework.Module.EcgResistance;
using AppFramework.Module.EcgResistance.Extensions;
using AppFramework.Module.EcgResistance.Models;
using AppFramework.Module.EcgResistance.Protocol;
using AppFramework.Module.EcgResistance.Testing;
using AppFramework.Module.EcgResistance.UI.ViewModels;
using AppFramework.Module.EcgResistance.UI.Views;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.EcgResistance.UI;

/// <summary>ECG 电阻模块入口；复用 TH2518A-30，判定由模块软件执行。</summary>
[TestModule("EcgResistance", Order = 6)]
public sealed class EcgResistanceModuleDescriptor : ITestModuleDescriptor
{
    private static readonly EcgResistanceDefinition TestDefinition = EcgResistanceDefinition.Instance;

    public string ModuleId => TestDefinition.ModuleId;
    public string DisplayNameKey => TestDefinition.DisplayNameKey;
    public Type ProfileSectionType => typeof(EcgResistanceProfileSection);
    public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = [];
    public ProcessingGraphDefinition CreateDefaultGraph() => new();

    /// <summary>PLC 地址权限表按工位发布（地址来自子站 AddressStart），供 PLC 设备功能页调试。</summary>
    public Func<int, IPlcAddressTable>? AddressTableFactory => EcgResistancePlcAddressTables.Create;
    public IModulePersistenceContribution? PersistenceContribution => null;
    public IModuleUploadContribution? UploadContribution => MesRelayOnlyUploadContribution.Instance;

    /// <summary>电阻家族只走 MesRelay：开工检查（校验）+ 完工上传，上传独占。</summary>
    public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
        [new(IntegrationEndpointIds.MesRelay, IntegrationUse.PreTestValidation | IntegrationUse.ResultUpload, UploadExclusive: true)];
    public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];
    public Type? StationViewModelType => typeof(EcgResistanceStationViewModel);
    public bool SupportsDeviceDebug => true;
    public ProfileSectionEditorDescriptor? ProfileSectionEditor => new(
        typeof(EcgResistanceProfileSectionEditorView),
        typeof(EcgResistanceProfileSectionEditorViewModel));
    public StationSettingsPanelDescriptor? StationSettingsPanel => new(
        typeof(EcgResistanceStationSettingsPanelView),
        typeof(EcgResistanceStationSettingsPanelViewModel));
    public Uri? ResourceDictionaryUri => new(
        "pack://application:,,,/AppFramework.Module.EcgResistance.UI;component/EcgResistanceModuleResourceDictionary.xaml",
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
        AllowedInstrumentTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { TestDefinition.InstrumentTypeId },
        Channels = [],
    };

    public IEnumerable<ServiceDescriptor> ContributeServices()
    {
        ServiceCollection services = new();
        services.AddEcgResistanceSystem(TestDefinition, _ => new EcgResistanceEngine());
        return services;
    }

    public IEnumerable<ServiceDescriptor> ContributeStationServices(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServiceCollection services = new();
        services.AddKeyedScoped<EcgResistanceContext>(ModuleId, (_, _) =>
            request.RootServices.GetRequiredKeyedService<EcgResistanceStateMachineFactory>(ModuleId)
                .CreateStationContext(request));
        return services;
    }

    public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        EcgResistanceContext context = request.RequireStateServices()
            .GetRequiredKeyedService<EcgResistanceContext>(ModuleId);
        request.RootServices.GetRequiredKeyedService<EcgResistanceStateMachineFactory>(ModuleId)
            .CreateMachine(context);
        return context;
    }

    public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);
        if (runtime is not EcgResistanceContext context || context.ModuleId != ModuleId) return null;
        return new EcgResistanceStationViewModel(context,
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
        if (runtime is not EcgResistanceContext context || context.ModuleId != ModuleId) return null;
        return new EcgResistanceDebugPanelViewModel(context,
            services.GetRequiredService<InstrumentCommandCoordinator>());
    }

    public object? CreateStationSettingsPanel(IStationHardwareBinding hardware, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        return new EcgResistanceStationSettingsPanelViewModel();
    }
}
