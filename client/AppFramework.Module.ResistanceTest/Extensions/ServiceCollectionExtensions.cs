using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.Integration;
using AppFramework.Module.ResistanceTest.Models;
using AppFramework.Module.ResistanceTest.Testing;
using AppFramework.Service.Profile.Manager;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.ResistanceTest.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddResistanceTestSystem(
        this IServiceCollection services, ResistanceTestDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);

        services.AddSingleton(InstrumentCommandCoordinator.Shared);
        services.AddKeyedSingleton<IResistanceTestEngine>(definition.ModuleId, (provider, _) => definition.EngineKind switch
        {
            ResistanceTestEngineKind.Keithley2602 => new Keithley2602InsulationEngine(
                provider.GetService<IInsulationSafetyFixture>()),
            ResistanceTestEngineKind.LcrSerial => new LcrSerialEngine(),
            ResistanceTestEngineKind.Th2518A30 => new EcgResistanceEngine(),
            _ => throw new InvalidOperationException($"不支持的电阻测试仪表类型：{definition.EngineKind}")
        });
        services.AddKeyedSingleton<ResistanceTestSubStationRunner>(definition.ModuleId, (provider, _) => new ResistanceTestSubStationRunner(
            definition,
            provider.GetRequiredKeyedService<IResistanceTestEngine>(definition.ModuleId),
            provider.GetRequiredService<InstrumentCommandCoordinator>()));
        services.AddKeyedSingleton<ResistanceTestStateMachineFactory>(definition.ModuleId, (provider, _) => new ResistanceTestStateMachineFactory(
            provider.GetRequiredService<IProfileManager>(),
            provider.GetRequiredService<IStateMachineManager>(),
            provider.GetRequiredService<IHardwareRegistry>(),
            provider.GetRequiredKeyedService<ResistanceTestSubStationRunner>(definition.ModuleId),
            definition,
            provider.GetService<IInsulationSafetyFixture>(),
            provider.GetService<PreTestValidationPipeline>()));
        return services;
    }
}
