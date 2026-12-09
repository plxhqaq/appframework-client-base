using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.Integration;
using AppFramework.Module.EcgResistance.Models;
using AppFramework.Module.EcgResistance.Testing;
using AppFramework.Service.Profile.Manager;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.EcgResistance.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddEcgResistanceSystem(
        this IServiceCollection services, EcgResistanceDefinition definition,
        Func<IServiceProvider, IEcgResistanceEngine> engineFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(engineFactory);

        services.AddSingleton(InstrumentCommandCoordinator.Shared);
        services.AddKeyedSingleton<IEcgResistanceEngine>(definition.ModuleId, (provider, _) => engineFactory(provider));
        services.AddKeyedSingleton<EcgResistanceSubStationRunner>(definition.ModuleId, (provider, _) => new EcgResistanceSubStationRunner(
            definition,
            provider.GetRequiredKeyedService<IEcgResistanceEngine>(definition.ModuleId),
            provider.GetRequiredService<InstrumentCommandCoordinator>()));
        services.AddKeyedSingleton<EcgResistanceStateMachineFactory>(definition.ModuleId, (provider, _) => new EcgResistanceStateMachineFactory(
            provider.GetRequiredService<IProfileManager>(),
            provider.GetRequiredService<IStateMachineManager>(),
            provider.GetRequiredService<IHardwareRegistry>(),
            provider.GetRequiredKeyedService<EcgResistanceSubStationRunner>(definition.ModuleId),
            definition,
            ScopedPreTestValidation.Create(provider, definition.ModuleId),
            provider.GetService<IRetestLimitGate>()));
        return services;
    }
}
