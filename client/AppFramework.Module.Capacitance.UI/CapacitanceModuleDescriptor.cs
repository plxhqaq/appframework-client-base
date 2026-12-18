using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module;
using AppFramework.Module.Integration;
using AppFramework.Module.Capacitance;
using AppFramework.Module.Capacitance.Extensions;
using AppFramework.Module.Capacitance.Models;
using AppFramework.Module.Capacitance.Protocol;
using AppFramework.Module.Capacitance.Testing;
using AppFramework.Module.Capacitance.UI.ViewModels;
using AppFramework.Module.Capacitance.UI.Views;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Persistence;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Upload;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.Capacitance.UI;

/// <summary>电容模块入口；LCR 命令由现场按实际仪表型号配置。</summary>
[TestModule("Capacitance", Order = 5)]
public sealed class CapacitanceModuleDescriptor : ITestModuleDescriptor
{
    private static readonly CapacitanceDefinition TestDefinition = CapacitanceDefinition.Instance;

    public string ModuleId => TestDefinition.ModuleId;
    public string DisplayNameKey => TestDefinition.DisplayNameKey;
    public Type ProfileSectionType => typeof(CapacitanceProfileSection);
    public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = [];
    public ProcessingGraphDefinition CreateDefaultGraph() => new();

    /// <summary>PLC 地址权限表按工位发布（地址块基址由 PLC 工位号映射写死），供 PLC 设备功能页调试。</summary>
    public Func<int, IPlcAddressTable>? AddressTableFactory => CapacitancePlcAddressTables.Create;
    public IModulePersistenceContribution? PersistenceContribution => CapacitancePersistenceContribution.Instance;
    public IModuleUploadContribution? UploadContribution => MesRelayOnlyUploadContribution.Instance;

    /// <summary>电阻家族只走 MesRelay：开工检查（校验）+ 完工上传，上传独占。</summary>
    public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
        [new(IntegrationEndpointIds.MesRelay, IntegrationUse.PreTestValidation | IntegrationUse.ResultUpload, UploadExclusive: true)];
    public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];
    public Type? StationViewModelType => typeof(CapacitanceStationViewModel);
    public bool SupportsDeviceDebug => true;
    public ProfileSectionEditorDescriptor? ProfileSectionEditor => new(
        typeof(CapacitanceProfileSectionEditorView),
        typeof(CapacitanceProfileSectionEditorViewModel));
    public StationSettingsPanelDescriptor? StationSettingsPanel => new(
        typeof(CapacitanceStationSettingsPanelView),
        typeof(CapacitanceStationSettingsPanelViewModel));
    public Uri? ResourceDictionaryUri => new(
        "pack://application:,,,/AppFramework.Module.Capacitance.UI;component/CapacitanceModuleResourceDictionary.xaml",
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
        services.AddCapacitanceSystem(TestDefinition, _ => new Uc2836BEngine());
        return services;
    }

    public IEnumerable<ServiceDescriptor> ContributeStationServices(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ServiceCollection services = new();
        services.AddKeyedScoped<CapacitanceContext>(ModuleId, (_, _) =>
            request.RootServices.GetRequiredKeyedService<CapacitanceStateMachineFactory>(ModuleId)
                .CreateStationContext(request));
        return services;
    }

    public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        CapacitanceContext context = request.RequireStateServices()
            .GetRequiredKeyedService<CapacitanceContext>(ModuleId);
        request.RootServices.GetRequiredKeyedService<CapacitanceStateMachineFactory>(ModuleId)
            .CreateMachine(context);
        return context;
    }

    public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);
        if (runtime is not CapacitanceContext context || context.ModuleId != ModuleId) return null;
        return new CapacitanceStationViewModel(context,
            services.GetRequiredService<IProfileManager>(),
            services.GetRequiredService<IConfigManager>(),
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
        if (runtime is not CapacitanceContext context || context.ModuleId != ModuleId) return null;
        return new CapacitanceDebugPanelViewModel(context,
            services.GetRequiredService<InstrumentCommandCoordinator>());
    }

    public object? CreateStationSettingsPanel(IStationHardwareBinding hardware, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        return new CapacitanceStationSettingsPanelViewModel();
    }
}
