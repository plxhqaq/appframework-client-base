using System.Text.Json;
using AppFramework.Communication.Upload;
using AppFramework.Core.Config.Model.Configuration;
using AppFramework.Data.Processing.Models;
using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.DataAcquisition.Abstractions;
using AppFramework.Hardware.DataAcquisition.Plugins;
using AppFramework.Hardware.PLC.Abstractions;
using AppFramework.Module.RightWiperMotor.Hardware;
using AppFramework.Module.RightWiperMotor.Models;
using AppFramework.Module.RightWiperMotor.UI.Services;
using AppFramework.Module.RightWiperMotor.UI.ViewModels;
using AppFramework.Module.RightWiperMotor.UI.Views;
using AppFramework.Module.RightWiperMotor.Upload;
using AppFramework.Service.Profile.Manager;
using AppFramework.Service.Profile.Models;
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
        Channels = [],
    };

    public Func<int, IPlcAddressTable>? AddressTableFactory => RightWiperPlcAddressTable.Create;

    public IModuleUploadContribution? UploadContribution => RightWiperUploadContribution.Instance;

    public IReadOnlyList<DataSourceDescriptor> DataSources { get; } = [];

    public ProcessingGraphDefinition CreateDefaultGraph() => new();

    public IEnumerable<ServiceDescriptor> ContributeServices()
    {
        ServiceCollection services = new();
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
        stationSection.AdbCommandTimeoutMs ??= profileSection?.AdbCommandTimeoutMs;
        stationSection.AdbRateLimitMs ??= profileSection?.AdbRateLimitMs;
        string plcName = string.IsNullOrWhiteSpace(request.PlcClientName) ? "ModbusTcpPlc" : request.PlcClientName;
        IPlcClient plc = root.GetRequiredService<IPlcManager>().Get(plcName);
        AdbDjiBoardClient board = new(
            FirstNonEmpty(stationSection.AdbPath, profileSection?.AdbPath),
            FirstNonEmpty(stationSection.AdbDeviceId, profileSection?.AdbDeviceId),
            stationSection.AdbCommandTimeoutMs ?? 5000,
            stationSection.AdbRateLimitMs ?? 800);
        RightWiperContext context = new(request.StationNumber, request.StationName, profileName, plc, board, stationSection)
        {
            Profile = profile,
            AddressTable = RightWiperPlcAddressTable.Create(request.StationNumber),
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

    public Type? StationViewModelType => null;

    public object? CreateStationViewModel(IStationRuntime runtime, IServiceProvider services) => null;

    public IReadOnlyList<ModulePageDescriptor> Pages { get; } = [];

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

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
