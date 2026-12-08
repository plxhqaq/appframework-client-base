using System.Text.Json;
using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Core.Config.Service;
using AppFramework.Core.Internationalization;
using AppFramework.Core.Share.Model;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Android;
using AppFramework.Hardware.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Hardware.Manager;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.Runtime;
using AppFramework.Module.RightWiperMotor.Services;
using AppFramework.Module.RightWiperMotor.UI.Services;
using AppFramework.Module.RightWiperMotor.UI.ViewModels;
using AppFramework.Module.RightWiperMotor.UI.Views;
using AppFramework.Module.RightWiperMotor.Upload;
using AppFramework.Module.Integration;
using AppFramework.Orchestration.Stations;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
using AppFramework.UI.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.RightWiperMotor.UI;

[TestModule(RightWiperContext.ModuleIdValue, Order = 7)]
public sealed class RightWiperModuleDescriptor : ITestModuleDescriptor
{
    public string ModuleId => RightWiperContext.ModuleIdValue;

    public string DisplayNameKey => "MOD_RightWiperMotor";
    public Type ProfileSectionType => typeof(RightWiperProfileSection);

    public ModuleCapabilities Capabilities { get; } = new()
    {
        AllowedCollectorTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        AllowedPlcTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { HardwareDeviceTypes.ModbusTcp },
        AllowedScanTypeIds = null,
        AllowedInstrumentTypeIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
        AllowedAndroidDeviceTypeIds = [HardwareDeviceTypes.AdbAndroid],
        Channels = [],
    };

    public Func<int, IPlcAddressTable>? AddressTableFactory => RightWiperPlcAddressTable.Create;

    public IModuleUploadContribution? UploadContribution => RightWiperUploadContribution.Instance;

    /// <summary>扫码外部校验只走 MES 过漏站（TestPermit193）；MesRelay 仅服务四个电阻模块。</summary>
    public IReadOnlyList<ModuleIntegrationBinding> IntegrationBindings { get; } =
        [new(IntegrationEndpointIds.Mes, IntegrationUse.PreTestValidation)];

    /// <summary>预览只需测试项；Zip 导出由模块声明固定格式文件与测试项清单。</summary>
    public IModulePersistenceContribution? PersistenceContribution => RightWiperPersistenceContribution.Instance;

    public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = [];

    public ProcessingGraphDefinition CreateDefaultGraph() => new();

    public IEnumerable<ServiceDescriptor> ContributeServices()
    {
        ServiceCollection services = new();
        services.AddSingleton<AndroidBoardCommandCoordinator>();
        services.AddSingleton<RightWiperStatisticsService>();
        services.AddSingleton<RightWiperResultCompletionService>();
        return services;
    }

    public IEnumerable<ServiceDescriptor> ContributeStationServices(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        IServiceProvider root = request.RootServices;
        string profileName = request.ProfileName ?? string.Empty;
        TestProfile? profile = string.IsNullOrWhiteSpace(profileName)
            ? null
            : root.GetRequiredService<IProfileManager>().GetProfile(profileName);
        RightWiperProfileSection? profileSection = profile?.ModuleSection as RightWiperProfileSection;
        RightWiperStationSection stationSection = ParseStationSection(request.ModuleSectionJson);
        string plcName = string.IsNullOrWhiteSpace(request.PlcClientName) ? "ModbusTcpPlc" : request.PlcClientName;
        IPlcClient plc = root.GetRequiredService<IPlcManager>().Get(plcName);
        if (string.IsNullOrWhiteSpace(request.AndroidDeviceName))
        {
            throw new InvalidOperationException(string.Format(
                LanguageManager.Instance["RW_Error_AndroidNotBound"],
                request.StationName));
        }

        IHardwareDevice? registeredAndroid = root.GetRequiredService<IHardwareRegistry>().Get(
            HardwareCategory.AndroidDevice,
            request.AndroidDeviceName);
        IAndroidBoardDevice android = registeredAndroid as IAndroidBoardDevice
            ?? throw new InvalidOperationException(string.Format(
                LanguageManager.Instance["RW_Error_AndroidMissing"],
                request.StationName,
                request.AndroidDeviceName));
        AdbDjiBoardClient board = new(android);
        AndroidBoardCommandGate boardCommandGate = root.GetRequiredService<AndroidBoardCommandCoordinator>().GetGate(android);
        RightWiperContext context = new(
            request.StationNumber,
            request.StationName,
            profileName,
            plc,
            board,
            stationSection,
            boardCommandGate,
            externalValidation: root.GetService<IScanExternalValidation>(),
            retestLimitGate: root.GetService<IRetestLimitGate>())
        {
            Profile = profile,
            AddressTable = RightWiperPlcAddressTable.Create(request.StationNumber),
            AndroidDevice = android,
        };

        ServiceCollection stationServices = new();
        stationServices.AddScoped(_ => context);
        return stationServices;
    }

    public IStationRuntime CreateStationRuntime(StationRuntimeRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        RightWiperContext context = request.RequireStateServices().GetRequiredService<RightWiperContext>();
        request.RootServices.GetRequiredService<IStateMachineManager>().Register(context.StateMachine);
        RightWiperResultCompletionService completion = request.RootServices.GetRequiredService<RightWiperResultCompletionService>();
        context.ResultCompletedHandler = snapshot => completion.SaveAndUploadAsync(context, snapshot);
        return context;
    }

    public Type? StationViewModelType => typeof(RightWiperStationViewModel);

    /// <inheritdoc />
    public int HomeStationColumns => 4;

    /// <summary>调试卡片含 PLC/Android 两段长地址表，两列排布换取横向可读性。</summary>
    public int DeviceDebugColumns => 2;

    public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);
        if (runtime is not RightWiperContext context)
        {
            return null;
        }

        return new RightWiperStationViewModel(
            context,
            services.GetRequiredService<IProfileManager>(),
            services.GetRequiredService<IConfigManager>(),
            services.GetRequiredService<IScanManager>(),
            services.GetRequiredService<INotificationService>(),
            services.GetRequiredService<RightWiperStatisticsService>());
    }

    public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];

    /// <inheritdoc />
    public bool SupportsDeviceDebug => true;

    /// <inheritdoc />
    public IDeviceDebugStationPanel? CreateDeviceDebugPanel(IStationRuntime runtime, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(services);
        return runtime is RightWiperContext context
            ? new RightWiperDebugPanelViewModel(context, services.GetRequiredService<IPermissionService>())
            : null;
    }

    public ProfileSectionEditorDescriptor? ProfileSectionEditor => new(
        typeof(RightWiperProfileSectionEditorView),
        typeof(RightWiperProfileSectionEditorViewModel));

    public StationSettingsPanelDescriptor? StationSettingsPanel => new(
        typeof(RightWiperStationSettingsPanelView),
        typeof(RightWiperStationSettingsPanelViewModel));

    public object? CreateStationSettingsPanel(IStationHardwareBinding hardware, IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(hardware);
        return new RightWiperStationSettingsPanelViewModel();
    }

    public Uri? ResourceDictionaryUri => new(
        "pack://application:,,,/AppFramework.Module.RightWiperMotor.UI;component/RightWiperMotorModuleResourceDictionary.xaml",
        UriKind.Absolute);

    private static RightWiperStationSection ParseStationSection(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new RightWiperStationSection();
        }

        try
        {
            return JsonSerializer.Deserialize<RightWiperStationSection>(json) ?? new RightWiperStationSection();
        }
        catch (JsonException)
        {
            return new RightWiperStationSection();
        }
    }

}
