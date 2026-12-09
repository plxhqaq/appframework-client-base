using AppFramework.FiniteStateMachine.Abstractions;
using AppFramework.Hardware.Instrument;
using AppFramework.Hardware.Manager;
using AppFramework.Module.Integration;
using AppFramework.Module.InsulationResistance.Models;
using AppFramework.Module.InsulationResistance.Testing;
using AppFramework.Service.Profile.Manager;
using Microsoft.Extensions.DependencyInjection;

namespace AppFramework.Module.InsulationResistance.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddInsulationResistanceSystem(
        this IServiceCollection services, InsulationResistanceDefinition definition,
        Func<IServiceProvider, IInsulationResistanceEngine> engineFactory)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(engineFactory);

        services.AddSingleton(InstrumentCommandCoordinator.Shared);
        services.AddKeyedSingleton<IInsulationResistanceEngine>(definition.ModuleId, (provider, _) => engineFactory(provider));
        services.AddKeyedSingleton<InsulationResistanceSubStationRunner>(definition.ModuleId, (provider, _) => new InsulationResistanceSubStationRunner(
            definition,
            provider.GetRequiredKeyedService<IInsulationResistanceEngine>(definition.ModuleId),
            provider.GetRequiredService<InstrumentCommandCoordinator>()));
        services.AddKeyedSingleton<InsulationResistanceStateMachineFactory>(definition.ModuleId, (provider, _) => new InsulationResistanceStateMachineFactory(
            provider.GetRequiredService<IProfileManager>(),
            provider.GetRequiredService<IStateMachineManager>(),
            provider.GetRequiredService<IHardwareRegistry>(),
            provider.GetRequiredKeyedService<InsulationResistanceSubStationRunner>(definition.ModuleId),
            definition,
            ScopedPreTestValidation.Create(provider, definition.ModuleId),
            provider.GetService<IRetestLimitGate>()));
        return services;
    }
}
